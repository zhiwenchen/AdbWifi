using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    internal async Task VerifyCaptureLive(string reportPath)
    {
        string adb = Environment.GetEnvironmentVariable("ADB_WIFI_CAPTURE_TEST_ADB") ?? throw new IOException("ADB path required");
        string requested = Environment.GetEnvironmentVariable("ADB_WIFI_CAPTURE_TEST_TRANSPORT") ?? throw new IOException("Transport required");
        string serial = Environment.GetEnvironmentVariable("ADB_WIFI_CAPTURE_TEST_SERIAL") ?? throw new IOException("Expected serial required");
        settings.Profile = new(serial, "", "Capture test", requested, "", true);
        settings.ScrcpyPath = "";
        CreateManager(adb);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        string transport = await Manager.VerifyTargetTransportAsync(requested, serial, deadline.Token);
        RenderStatus(new("无线已连接", "已验证测试设备"));
        string name = Path.Combine(storage.DirectoryPath, "采集验证 " + Guid.NewGuid().ToString("N"));
        var videos = new List<string>();
        var results = new List<string>();
        try
        {
            bool skipMirror = Environment.GetEnvironmentVariable("ADB_WIFI_CAPTURE_SKIP_MIRROR") == "1";
            for (int attempt = 0; attempt < (skipMirror ? 2 : 3); attempt++)
            {
                string video = name + "-" + attempt + ".mp4";
                videos.Add(video);
                if (attempt == 2)
                {
                    var mirrorStart = MirrorStartInfo(ScrcpyPath, adb, transport, "Capture regression");
                    mirrorReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    mirrorStart.ArgumentList.Add("--no-audio");
                    mirrorStart.ArgumentList.Add("--time-limit=15");
                    mirrorProcess = System.Diagnostics.Process.Start(mirrorStart) ?? throw new IOException("Mirror test did not start");
                    _ = ObserveMirroringAsync(mirrorProcess);
                }
                await StartRecordingAsync(new Device(transport, "device", "Capture test", false), serial, video);
                var session = recording ?? throw new IOException("Recording did not enter the UI session");
                if (!recordingButton.Enabled || !recordingButton.Danger || recordingButton.Text != "停止录屏" ||
                    recordingButton.Glyph != "\uE71A" ||
                    !trayStopRecording.Available || !trayStopRecording.Enabled || trayStopRecording.Text != "停止录屏")
                    throw new IOException("Stop must be visible and enabled as soon as the recorder starts");
                if (attempt == 0)
                {
                    if (!footer.Text.Contains("准备")) throw new IOException("UI advertised recording before it was ready");
                    recordingButton.PerformClick();
                }
                else
                {
                    await session.Ready.WaitAsync(deadline.Token);
                    await Task.Delay(1200, deadline.Token);
                    UpdateRecordingIndicator();
                    if (!footer.Text.Contains("录屏中") || session.Elapsed.TotalSeconds < 2 || !tray.Text.Contains("录屏中"))
                        throw new IOException("Recording clock is missing");
                    if (attempt == 1)
                    {
                        MinimizeToTray();
                        trayMenu.Opacity = 0;
                        trayMenu.Show(Cursor.Position);
                        if (!trayStopRecording.Visible || !trayStopRecording.Enabled)
                            throw new IOException("Tray stop menu item is not accessible while minimized");
                        trayStopRecording.PerformClick();
                        trayMenu.Close(ToolStripDropDownCloseReason.ItemClicked);
                    }
                    else recordingButton.PerformClick();
                }
                if (recording is not null && (!recordingStopping || recordingButton.Enabled || trayStopRecording.Enabled ||
                    recordingButton.Glyph != "\uE74E" || recordingButton.Danger))
                    throw new IOException($"Stop did not enter the saving state: attempt={attempt}, stopping={recordingStopping}, button={recordingButton.Enabled}, tray={trayStopRecording.Enabled}, status={footer.Text}");
                await session.Completion.WaitAsync(deadline.Token);
                await recordingObservation.WaitAsync(deadline.Token);
                if (attempt == 1) RestoreWindow();
                if (!ScreenRecording.IsFinishedMp4(video)) throw new IOException("Stopping did not finalize the MP4");
                if (recording is not null || recordingStopping || !recordingButton.Enabled || recordingButton.Danger ||
                    recordingButton.Text != "录屏" || recordingButton.Glyph != "\uE714" || trayStopRecording.Available)
                    throw new IOException($"UI did not reset after saving: stopping={recordingStopping}, busy={busy}, state={lastStatus.State}, choosing={choosingDevice}, target={CurrentDeviceTarget()?.Device.Serial}, parent={Enabled}, button={recordingButton.Enabled}");
                results.Add("PASS recording " + attempt + " finalized and released the UI; early-stop=" + (attempt == 0) + ", tray-stop=" + (attempt == 1));
            }
            string protectedOutput = name + "-existing.mp4";
            videos.Add(protectedOutput);
            await File.WriteAllTextAsync(protectedOutput, "keep existing file", deadline.Token);
            var invalidStart = ScrcpyStartInfo(RecordingScrcpyPath, adb, transport);
            invalidStart.ArgumentList.Add("--adbwifi-invalid-test-option");
            var failedSession = new ScreenRecording(invalidStart, protectedOutput, storage.Log);
            try
            {
                await failedSession.Completion;
                throw new InvalidOperationException("A failed recorder was reported as successful");
            }
            catch (IOException) { }
            try { await failedSession.Ready; } catch (IOException) { }
            if (await File.ReadAllTextAsync(protectedOutput, deadline.Token) != "keep existing file")
                throw new IOException("A failed recording overwrote an existing output file");
            results.Add("PASS startup failure preserves the existing destination file");
            File.Delete(protectedOutput);
            videos.Remove(protectedOutput);
            File.WriteAllLines(reportPath, results);
            if (Environment.GetEnvironmentVariable("ADB_WIFI_CAPTURE_KEEP_FILES") == "1")
                File.WriteAllLines(reportPath + ".videos", videos);
        }
        finally
        {
            StopMirroring();
            if (recording is { } active) { active.RequestStop(); await active.Completion; }
            if (Environment.GetEnvironmentVariable("ADB_WIFI_CAPTURE_KEEP_FILES") != "1")
                foreach (string video in videos) File.Delete(video);
        }
    }
}
