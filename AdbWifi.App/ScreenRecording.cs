using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AdbWifi.App;

internal sealed class ScreenRecording
{
    private readonly Process process;
    private readonly object processLock = new();
    private readonly TaskCompletionSource<long> outputStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool processDisposed;
    private bool stopRequested;
    private bool ready;
    private string lastError = "";

    public Task Completion { get; }
    public Task Ready { get; }
    public bool IsReady { get { lock (processLock) return ready; } }
    public TimeSpan Elapsed => outputStarted.Task.IsCompletedSuccessfully
        ? Stopwatch.GetElapsedTime(outputStarted.Task.Result) : TimeSpan.Zero;

    public ScreenRecording(ProcessStartInfo start, string destination, Action<string> log)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".adbwifi-{Guid.NewGuid():N}.mp4");
        using (File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
        // A hidden console and a dedicated process group allow scrcpy to finish the MP4 on Ctrl+Break.
        start.CreateNoWindow = false;
        start.CreateNewProcessGroup = true;
        start.WindowStyle = ProcessWindowStyle.Hidden;
        foreach (string option in new[] { "--no-window", "--no-playback", "--no-control", "--no-audio", "--record=" + temporary })
            start.ArgumentList.Add(option);
        process = new Process { StartInfo = start };
        void OnOutput(object sender, DataReceivedEventArgs args)
        {
            if (args.Data is not { Length: > 0 } line) return;
            if (line.Contains("Recording started to ", StringComparison.Ordinal)) outputStarted.TrySetResult(Stopwatch.GetTimestamp());
            if (line.Contains("ERROR:", StringComparison.Ordinal)) lastError = line;
            log("scrcpy 录屏: " + line);
        }
        process.OutputDataReceived += OnOutput;
        process.ErrorDataReceived += OnOutput;
        try
        {
            if (!process.Start()) throw new IOException("无法启动 scrcpy 录屏。");
        }
        catch { process.Dispose(); File.Delete(temporary); throw; }
        Completion = CompleteAsync(temporary, destination, log);
        Ready = WaitUntilReadyAsync();
    }

    private async Task WaitUntilReadyAsync()
    {
        try
        {
            Task first = await Task.WhenAny(outputStarted.Task, Completion).WaitAsync(TimeSpan.FromSeconds(25)).ConfigureAwait(false);
            if (first == Completion)
            {
                await Completion.ConfigureAwait(false);
                return;
            }
            // The file-open log precedes the first encoded frame. Give the encoder a short recording interval.
            await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            lock (processLock)
            {
                ready = true;
                if (stopRequested) SignalStop();
            }
        }
        catch (TimeoutException)
        {
            lock (processLock) SignalStop();
            throw new IOException("手机录屏启动超时，请检查手机和网络后重新录制。");
        }
    }

    public void RequestStop()
    {
        lock (processLock)
        {
            stopRequested = true;
            if (ready || Ready.IsFaulted) SignalStop();
        }
    }

    private void SignalStop()
    {
        if (processDisposed || process.HasExited) return;
        uint group = (uint)process.Id;
        bool attached = AttachConsole(group);
        if (!attached)
        {
            int error = Marshal.GetLastWin32Error();
            if (process.HasExited) return;
            var consoleProcesses = new uint[128];
            uint count = GetConsoleProcessList(consoleProcesses, (uint)consoleProcesses.Length);
            if (!consoleProcesses.Take((int)Math.Min(count, (uint)consoleProcesses.Length)).Contains(group))
                throw new Win32Exception(error, "无法连接录屏进程以完成保存，请重试停止。");
        }
        try
        {
            if (!GenerateConsoleCtrlEvent(1, group))
            {
                int error = Marshal.GetLastWin32Error();
                if (!process.HasExited) throw new Win32Exception(error, "无法通知录屏进程停止。");
            }
        }
        finally { if (attached) FreeConsole(); }
    }

    private async Task CompleteAsync(string temporary, string destination, Action<string> log)
    {
        bool valid = false;
        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync().ConfigureAwait(false);
            valid = File.Exists(temporary) && IsFinishedMp4(temporary);
            if (!valid) throw new IOException(lastError.Length > 0 ? lastError :
                $"录屏在取得有效画面前结束，请解锁手机后重试。（退出 {process.ExitCode}，文件 {(File.Exists(temporary) ? new FileInfo(temporary).Length : 0)} 字节）");
            try { File.Move(temporary, destination, overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { throw new IOException("无法写入所选路径，录屏文件保存在 " + temporary, e); }
            log("录屏已保存：" + destination);
        }
        finally
        {
            lock (processLock)
            {
                processDisposed = true;
                process.Dispose();
            }
            if (!valid) try { File.Delete(temporary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log("无法清理录屏临时文件：" + e.Message); }
        }
    }

    internal static bool IsFinishedMp4(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[8];
        Span<byte> extendedSize = stackalloc byte[8];
        bool hasType = false, hasFrames = false, hasMetadata = false;
        while (file.Length - file.Position >= header.Length)
        {
            long start = file.Position;
            file.ReadExactly(header);
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size == 1)
            {
                if (file.Length - file.Position < extendedSize.Length) return false;
                file.ReadExactly(extendedSize);
                size = BinaryPrimitives.ReadUInt64BigEndian(extendedSize);
            }
            else if (size == 0) size = (ulong)(file.Length - start);
            ulong headerSize = (ulong)(file.Position - start);
            if (size < headerSize || size > (ulong)(file.Length - start)) return false;
            var type = header[4..];
            hasType |= type.SequenceEqual("ftyp"u8);
            hasFrames |= type.SequenceEqual("mdat"u8) && size > headerSize;
            hasMetadata |= type.SequenceEqual("moov"u8) && size > headerSize;
            file.Position = start + (long)size;
        }
        return hasType && hasFrames && hasMetadata && file.Position == file.Length;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroupId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList([Out] uint[] processList, uint count);
}
