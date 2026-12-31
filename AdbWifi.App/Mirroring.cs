using System.ComponentModel;
using System.Diagnostics;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    private readonly ModernButton mirrorButton = new() { Text = "手机镜像", Quiet = true };
    private Process? mirrorProcess;
    private TaskCompletionSource<bool> mirrorReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string mirrorDeviceName = "";
    private bool mirrorStopping;
    private bool mirrorFailed;

    private static string BundledToolsDirectory => Path.Combine(AppContext.BaseDirectory, "Tools", "scrcpy");
    private string ScrcpyPath => File.Exists(settings.ScrcpyPath) ? settings.ScrcpyPath : Path.Combine(BundledToolsDirectory, "scrcpy.exe");

    private void InitializeMirroring()
    {
        Controls.Add(mirrorButton);
        mirrorButton.Click += async (_, _) =>
        {
            if (mirrorProcess is not null) StopMirroring();
            else await StartMirroringAsync();
        };
    }

    private static string RequireScrcpyFolder(string executable)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable) ||
            !Path.GetFileName(executable).Equals("scrcpy.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择已解压的 scrcpy.exe。");
        string directory = Path.GetDirectoryName(executable)!;
        if (!File.Exists(Path.Combine(directory, "scrcpy-server")))
            throw new IOException("找不到 scrcpy-server，请保留完整的 scrcpy 解压目录。");
        return directory;
    }

    private string? PickScrcpy(IWin32Window owner)
    {
        using var picker = new OpenFileDialog
        {
            Title = "选择 scrcpy.exe", Filter = "scrcpy|scrcpy.exe", CheckFileExists = true,
            InitialDirectory = Path.GetDirectoryName(ScrcpyPath) ?? ""
        };
        if (picker.ShowDialog(owner) != DialogResult.OK) return null;
        try { RequireScrcpyFolder(picker.FileName); }
        catch (IOException e)
        {
            MessageBox.Show(owner, e.Message, "手机镜像", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        settings.ScrcpyPath = picker.FileName;
        Save();
        return picker.FileName;
    }

    private static ProcessStartInfo ScrcpyStartInfo(string executable, string adb, string transport)
    {
        string directory = RequireScrcpyFolder(executable);
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        start.Environment["ADB"] = adb;
        start.Environment["SCRCPY_SERVER_PATH"] = Path.Combine(directory, "scrcpy-server");
        foreach (string argument in new[] { "--serial", transport, "--max-size=1600", "--max-fps=30" })
            start.ArgumentList.Add(argument);
        return start;
    }

    private static ProcessStartInfo MirrorStartInfo(string executable, string adb, string transport, string deviceName)
    {
        var start = ScrcpyStartInfo(executable, adb, transport);
        start.ArgumentList.Add("--window-title");
        start.ArgumentList.Add("手机镜像 · " + deviceName);
        return start;
    }

    private async Task StartMirroringAsync()
    {
        if (busy || closing || mirrorProcess is not null || CurrentDeviceTarget() is not { } target) return;
        string? executable = ScrcpyPath;
        if (!File.Exists(executable)) executable = PickScrcpy(this);
        if (executable is null) return;

        await Work(async ct =>
        {
            mirrorFailed = false;
            try
            {
                string transport = await Manager.VerifyTargetTransportAsync(target.Device.Serial, target.ExpectedSerial, ct);
                if (recording is { } activeRecording) await activeRecording.Ready.WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                mirrorDeviceName = target.Device.DisplayName;
                var start = MirrorStartInfo(executable, adbPath, transport, mirrorDeviceName);
                mirrorReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var process = Process.Start(start) ?? throw new IOException("无法启动 scrcpy。");
                mirrorProcess = process;
                storage.Log("正在打开手机镜像：" + mirrorDeviceName);
                _ = ObserveMirroringAsync(process);
            }
            catch (Exception e) when (e is IOException or Win32Exception or TimeoutException or UnauthorizedAccessException or ArgumentException)
            { MirrorFailure(e.Message); }
        }, silentCancellation: true);
    }

    private void LogScrcpyOutput(object sender, DataReceivedEventArgs args)
    {
        if (args.Data?.Contains("Texture", StringComparison.Ordinal) == true) mirrorReady.TrySetResult(true);
        if (!string.IsNullOrWhiteSpace(args.Data)) storage.Log("scrcpy: " + args.Data);
    }

    private async Task ObserveMirroringAsync(Process process)
    {
        try
        {
            process.OutputDataReceived += LogScrcpyOutput;
            process.ErrorDataReceived += LogScrcpyOutput;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync();
            if (!closing && !mirrorStopping && process.ExitCode != 0)
                MirrorFailure($"scrcpy 已退出（代码 {process.ExitCode}），请检查连接详情中的日志。");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or Win32Exception)
        {
            StopMirroring();
            if (!closing) MirrorFailure(e.Message);
        }
        finally
        {
            mirrorReady.TrySetResult(false);
            mirrorProcess = null;
            mirrorStopping = false;
            process.Dispose();
            if (!closing) UpdateDeviceCard();
        }
    }

    private void StopMirroring()
    {
        if (mirrorProcess is not { } process || mirrorStopping) return;
        try
        {
            mirrorStopping = true;
            process.Refresh();
            if (!process.HasExited && !process.CloseMainWindow()) process.Kill();
        }
        catch (InvalidOperationException) { /* The session may have just exited. */ }
        catch (Win32Exception e)
        {
            mirrorStopping = false;
            if (!closing) MirrorFailure(e.Message);
        }
        if (!closing) UpdateDeviceCard();
    }

    private void MirrorFailure(string message)
    {
        mirrorFailed = true;
        storage.Log("手机镜像失败：" + message);
        UpdateDeviceCard();
    }

    private void UpdateMirrorStatus()
    {
        mirrorButton.Enabled = !busy && !mirrorStopping && (mirrorProcess is not null || CurrentDeviceTarget() is not null);
        mirrorButton.Text = mirrorStopping ? "正在结束…" : mirrorProcess is null ? "手机镜像" : "结束镜像";
        tips.SetToolTip(mirrorButton, mirrorProcess is null ? "在独立窗口查看并用鼠标、键盘操作当前设备。" : "当前镜像：" + mirrorDeviceName);
        if (mirrorFailed && string.IsNullOrEmpty(shortNotice.Text)) shortNotice.Text = "镜像遇到问题，查看详情 ↗";
    }
}
