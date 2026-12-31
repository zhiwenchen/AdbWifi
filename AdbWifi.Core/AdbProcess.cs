using System.Diagnostics;

namespace AdbWifi.Core;

public sealed class AdbProcess(string executable, Action<string> log) : IAdb
{
    public Task<CommandResult> RunAsync(IReadOnlyList<string> args, CancellationToken token, int timeoutSeconds = 8, string? input = null) =>
        RunCoreAsync(args, token, timeoutSeconds, input, null);

    public async Task CapturePngAsync(string transport, Stream destination, CancellationToken token)
    {
        // Some Android builds translate line endings even with `shell -T`.
        var result = await RunCoreAsync(["-s", transport, "exec-out", "screencap", "-p"], token, 20, null, destination);
        if (!result.Ok)
            throw new IOException("手机截屏失败，请确认手机已解锁，并切换到允许截屏的页面。" +
                (result.Output.Length == 0 ? "" : Environment.NewLine + result.Output));
    }

    private async Task<CommandResult> RunCoreAsync(IReadOnlyList<string> args, CancellationToken token, int timeoutSeconds, string? input, Stream? destination)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using var process = new Process { StartInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true
        }};
        foreach (string arg in args) process.StartInfo.ArgumentList.Add(arg);
        // Keep the same server (5037 or the user's configured server) as Android Studio / other tools.
        log("adb " + string.Join(' ', args));
        try
        {
            process.Start();
            var stdout = ReadOutputAsync(process.StandardOutput, destination, deadline.Token);
            var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
            try
            {
                if (input is not null) await process.StandardInput.WriteLineAsync(input.AsMemory(), deadline.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(deadline.Token);
                var output = ((await stdout) + "\n" + (await stderr)).Trim();
                // Pairing secrets are sent through stdin and never written to log files.
                if (input is not null) output = output.Replace(input, "[已隐藏]");
                if (!process.ExitCode.Equals(0)) log($"失败 ({process.ExitCode}): {output}");
                return new(process.ExitCode, output);
            }
            finally
            {
                try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                // Observe readers even when cancellation or stdin failure interrupts a client.
                deadline.Cancel();
                try { await Task.WhenAll(stdout, stderr); } catch (OperationCanceledException) { } catch (IOException) { }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            log($"命令 {args[0]} 超时 ({timeoutSeconds}s)，已终止本次客户端。");
            throw new TimeoutException($"ADB 命令超时：{args[0]}。请检查手机、网络或 ADB 服务。");
        }
    }

    private static async Task<string> ReadOutputAsync(StreamReader stdout, Stream? destination, CancellationToken token)
    {
        if (destination is null) return await stdout.ReadToEndAsync(token);
        await stdout.BaseStream.CopyToAsync(destination, token);
        return "";
    }

    public static string? Find()
    {
        var dirs = new List<string?> { AppContext.BaseDirectory,
            Environment.GetEnvironmentVariable("ANDROID_HOME") is { } home ? Path.Combine(home, "platform-tools") : null,
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT") is { } sdk ? Path.Combine(sdk, "platform-tools") : null,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools") };
        dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        return dirs.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => Path.Combine(d!.Trim('"'), "adb.exe")).FirstOrDefault(File.Exists);
    }
}
