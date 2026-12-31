using System.ComponentModel;
using System.Drawing.Imaging;
using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    private readonly ModernButton screenshotButton = new() { Text = "截屏", Quiet = true };
    private readonly ModernButton recordingButton = new() { Text = "录屏", Quiet = true };
    private readonly ToolStripMenuItem trayStopRecording = new() { Available = false };
    private bool connectingRecorder;
    private ScreenRecording? recording;
    private Task recordingObservation = Task.CompletedTask;
    private static string RecordingScrcpyPath => Path.Combine(AppContext.BaseDirectory, "Tools", "scrcpy-record", "scrcpy.exe");
    private bool recordingStopping;
    private string captureNotice = "";
    private bool captureFailed;
    private DateTimeOffset captureNoticeUntil;

    private void InitializeScreenCapture()
    {
        Controls.AddRange([screenshotButton, recordingButton]);
        screenshotButton.Click += async (_, _) => await TakeScreenshotAsync();
        recordingButton.Click += async (_, _) =>
        {
            if (recording is null && !connectingRecorder) await StartRecordingAsync();
            else await StopRecordingAsync();
        };
        trayStopRecording.Click += async (_, _) => await StopRecordingAsync();
        tips.SetToolTip(screenshotButton, "将当前设备画面保存为 PNG");
    }

    private string? PickCaptureFile(bool video)
    {
        string extension = video ? "mp4" : "png";
        using var picker = new SaveFileDialog
        {
            Title = video ? "保存手机录屏" : "保存手机截屏",
            Filter = video ? "MP4 视频 (*.mp4)|*.mp4" : "PNG 图片 (*.png)|*.png",
            DefaultExt = extension,
            FileName = $"{(video ? "录屏" : "截屏")}_{DateTime.Now:yyyyMMdd_HHmmss}.{extension}",
            InitialDirectory = Environment.GetFolderPath(video ? Environment.SpecialFolder.MyVideos : Environment.SpecialFolder.MyPictures),
            AddExtension = true, OverwritePrompt = true, CheckPathExists = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return null;
        if (Path.GetExtension(picker.FileName).Equals("." + extension, StringComparison.OrdinalIgnoreCase)) return picker.FileName;
        ShowCaptureNotice(video ? "录屏失败" : "截屏失败", new IOException("请使用 ." + extension + " 扩展名。"));
        return null;
    }

    private async Task TakeScreenshotAsync()
    {
        if (busy || closing || CurrentDeviceTarget() is not { } target) return;
        if (PickCaptureFile(video: false) is not { } path) return;
        await Work(async ct =>
        {
            try
            {
                string transport = await Manager.VerifyTargetTransportAsync(target.Device.Serial, target.ExpectedSerial, ct);
                await SaveScreenshotAsync(new AdbProcess(adbPath, storage.Log), transport, path, ct);
                storage.Log("截屏已保存：" + path);
                ShowCaptureNotice("截屏已保存 · " + Path.GetFileName(path));
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or Win32Exception or ArgumentException)
            { ShowCaptureNotice("截屏失败", e); }
        }, silentCancellation: true);
    }

    private static async Task SaveScreenshotAsync(AdbProcess adb, string transport, string path, CancellationToken ct)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".adbwifi-{Guid.NewGuid():N}.png");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                await adb.CapturePngAsync(transport, output, ct);
            try
            {
                using var input = File.OpenRead(temporary);
                using var image = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
                if (image.RawFormat.Guid != ImageFormat.Png.Guid) throw new IOException("手机没有返回有效的 PNG 图片。");
            }
            catch (Exception e) when (e is ArgumentException or OutOfMemoryException)
            { throw new IOException("手机没有返回有效的 PNG 图片，请切换到允许截屏的页面。", e); }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task StartRecordingAsync()
    {
        if (busy || closing || recording is not null || CurrentDeviceTarget() is not { } target) return;
        if (PickCaptureFile(video: true) is not { } path) return;
        await StartRecordingAsync(target.Device, target.ExpectedSerial, path);
    }

    private async Task StartRecordingAsync(Device device, string? expectedSerial, string path)
    {
        await Work(async ct =>
        {
            connectingRecorder = true;
            captureNotice = "";
            UpdateDeviceCard();
            try
            {
                await BeginRecordingAsync(device, expectedSerial, path, ct);
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or Win32Exception or ArgumentException)
            { ShowCaptureNotice("录屏失败", e); }
            finally { connectingRecorder = false; }
        }, silentCancellation: true);
    }

    private async Task BeginRecordingAsync(Device target, string? expectedSerial, string path, CancellationToken ct)
    {
        string transport = await Manager.VerifyTargetTransportAsync(target.Serial, expectedSerial, ct);
        // scrcpy versions share an upload name until the running server has loaded and unlinked its JAR.
        if (mirrorProcess is not null && !await mirrorReady.Task.WaitAsync(TimeSpan.FromSeconds(25), ct))
            throw new IOException("镜像启动未完成，请重新打开镜像后录屏。");
        var wake = await new AdbProcess(adbPath, storage.Log).RunAsync(["-s", transport, "shell", "input", "keyevent", "KEYCODE_WAKEUP"], ct);
        wake.EnsureSuccess();
        var start = ScrcpyStartInfo(RecordingScrcpyPath, adbPath, transport);
        ct.ThrowIfCancellationRequested();
        var session = new ScreenRecording(start, path, storage.Log);
        recording = session;
        recordingObservation = ObserveRecordingAsync(session, path);
        _ = ObserveRecordingReadyAsync(session);
    }

    private async Task ObserveRecordingReadyAsync(ScreenRecording session)
    {
        try { await session.Ready; }
        catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException)
        { if (recording == session) ShowCaptureNotice("录屏启动失败", e); }
        if (!closing) UpdateDeviceCard();
    }

    private async Task ObserveRecordingAsync(ScreenRecording session, string path)
    {
        try
        {
            await session.Completion;
            ShowCaptureNotice("录屏已保存 · " + Path.GetFileName(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        { ShowCaptureNotice("录屏失败", e); }
        finally
        {
            recording = null;
            recordingStopping = false;
            if (!closing) UpdateDeviceCard();
        }
    }

    private async Task<bool> StopRecordingAsync()
    {
        if (recording is not { } session)
        {
            if (connectingRecorder) operation?.Cancel();
            return true;
        }
        Task observation = recordingObservation;
        try
        {
            if (!recordingStopping)
            {
                session.RequestStop();
                recordingStopping = true;
                UpdateDeviceCard();
            }
            if (!session.Ready.IsFaulted) await session.Ready.WaitAsync(TimeSpan.FromSeconds(28));
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(12));
            await observation;
            if (!closing) UpdateDeviceCard();
            return true;
        }
        catch (Exception) when (session.Completion.IsFaulted)
        {
            await observation; // The observer reports the error and releases the UI session.
            return true;
        }
        catch (Exception e) when (e is TimeoutException or Win32Exception or InvalidOperationException or IOException)
        {
            recordingStopping = false;
            ShowCaptureNotice("录屏未能停止", e);
            return false;
        }
    }

    private void FinishRecordingOnClose()
    {
        if (recording is not { } session) return;
        try
        {
            if (!recordingStopping) session.RequestStop();
            session.Completion.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or AggregateException)
        { storage.Log("退出时录屏未能完成保存：" + e.Message); }
    }

    private void ShowCaptureNotice(string message, Exception? error = null)
    {
        if (error is not null) storage.Log(message + "：" + error.Message);
        if (closing) return;
        captureNotice = message;
        captureFailed = error is not null;
        captureNoticeUntil = DateTimeOffset.UtcNow.AddSeconds(25);
        if (!offline && tray.Visible) tray.ShowBalloonTip(5000, "ADB Wi-Fi", message, captureFailed ? ToolTipIcon.Warning : ToolTipIcon.Info);
        UpdateDeviceCard();
    }

    private void UpdateScreenCaptureStatus()
    {
        bool ready = !busy && CurrentDeviceTarget() is not null;
        screenshotButton.Enabled = ready;
        bool active = connectingRecorder || recording is not null;
        recordingButton.Enabled = !recordingStopping && (active || ready);
        recordingButton.Danger = active && !recordingStopping;
        var (glyph, title, subtitle, hint) = recordingStopping
            ? ("\uE74E", "正在保存…", "请稍候", "正在保存录屏文件")
            : recording is not null
                ? ("\uE71A", "停止录屏", "结束并保存", "停止录屏并保存 MP4")
                : connectingRecorder
                    ? ("\uE711", "取消准备", "正在连接手机", "取消连接，不生成视频")
                    : ("\uE714", "录屏", "保存为 MP4", "录制当前设备画面，停止后保存为 MP4");
        recordingButton.Glyph = glyph;
        recordingButton.Subtitle = subtitle;
        recordingButton.Text = title;
        tips.SetToolTip(recordingButton, hint);
        trayStopRecording.Available = active;
        trayStopRecording.Enabled = !recordingStopping;
        trayStopRecording.Text = recordingButton.Text;
        if (active) UpdateRecordingIndicator();
        else tray.Text = "ADB Wi-Fi · " + lastStatus.State;
        if (DateTimeOffset.UtcNow >= captureNoticeUntil || captureNotice.Length == 0) return;
        shortNotice.Text = captureFailed ? captureNotice + "，查看详情 ↗" : captureNotice;
    }

    private void UpdateRecordingIndicator()
    {
        string status = recordingStopping ? "正在保存录屏…" :
            recording is null ? "正在连接手机…" :
            recording.Ready.IsFaulted ? "录屏启动异常，请点击停止录屏" :
            !recording.IsReady ? "正在准备录屏，可点击停止录屏" :
            $"录屏中  {recording.Elapsed:hh\\:mm\\:ss}";
        footer.Text = "●  " + status;
        footer.ForeColor = Theme.Danger;
        tray.Text = "ADB Wi-Fi · " + status;
    }
}
