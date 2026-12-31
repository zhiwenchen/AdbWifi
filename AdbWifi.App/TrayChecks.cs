using System.Diagnostics;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    private void VerifyRepeatLaunch(Guid previewId)
    {
        var start = new ProcessStartInfo(Application.ExecutablePath)
        {
            UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "--smoke-activation-probe", previewId.ToString() }
        };
        using var second = Process.Start(start) ?? throw new IOException("Could not launch the activation probe");
        var deadline = Environment.TickCount64 + 12000;
        while ((!second.HasExited || !Visible) && Environment.TickCount64 < deadline)
        {
            Application.DoEvents();
            if (second.HasExited && second.ExitCode != 0) break;
            Thread.Sleep(10);
        }
        if (!second.HasExited)
        {
            second.Kill();
            throw new TimeoutException("Repeat launch was blocked by a dialog");
        }
        if (second.ExitCode != 0 || !Visible || !Native.IsWindowVisible(Handle) || Native.IsIconic(Handle) || tray.Visible)
            throw new InvalidOperationException($"Repeat launch did not restore the running instance (exit {second.ExitCode})");
    }

    internal void VerifyTrayStartup(string reportPath, Guid previewId)
    {
        var lines = new List<string>();
        if (Visible || !tray.Visible || IsDisposed)
            throw new InvalidOperationException("Tray startup did not hide the initial window");
        if (Icon is null || tray.Icon is null || tray.Icon.Width != SystemInformation.SmallIconSize.Width)
            throw new InvalidOperationException("The tray did not load the small application icon");
        foreach (int pixels in new[] { 16, 20, 24, 28, 32, 40, 48, 64, 96, 128, 256 })
        {
            // WinForms' stream constructor treats the ICO directory byte for 256px
            // as zero. Use the shell for the Explorer frame, as Windows does.
            using var icon = pixels == 256
                ? System.Drawing.Icon.ExtractIcon(Environment.ProcessPath!, 0, pixels)
                    ?? throw new InvalidOperationException("Missing Explorer icon")
                : AppArtwork.Icon(pixels);
            using var preview = icon.ToBitmap();
            if (preview.Width != pixels || preview.Height != pixels || preview.GetPixel(0, 0).A > 16 ||
                preview.GetPixel(pixels / 2, pixels / 2).A < 240)
                throw new InvalidOperationException($"Invalid application icon at {pixels}px");
        }
        lines.Add("PASS window and tray icons, 11 embedded sizes and transparent corners");
        VerifyRepeatLaunch(previewId);
        MinimizeToTray();
        VerifyRepeatLaunch(previewId);
        MinimizeToTray();
        lines.Add("PASS two separate launches restore the original tray window and exit without a dialog");
        for (int i = 0; i < 5; i++)
        {
            trayMenu.Items[0].PerformClick(); Application.DoEvents();
            if (!Visible || !Native.IsWindowVisible(Handle) || Native.IsIconic(Handle) || WindowState != FormWindowState.Normal || tray.Visible ||
                !Screen.AllScreens.Any(s => Rectangle.Intersect(s.WorkingArea, Bounds).Width >= 100 &&
                    Rectangle.Intersect(s.WorkingArea, Bounds).Height >= 100))
                throw new InvalidOperationException($"Tray restore is not on screen: Visible={Visible}, State={WindowState}, Bounds={Bounds}");
            MinimizeToTray(); Application.DoEvents();
        }
        lines.Add("PASS tray startup followed by five restore/hide cycles produces an on-screen normal window");
        trayMenu.Items[0].PerformClick(); Application.DoEvents();
        Location = new Point(-32000, -32000);
        MinimizeToTray(); trayMenu.Items[0].PerformClick(); Application.DoEvents();
        if (!Screen.AllScreens.Any(s => Rectangle.Intersect(s.WorkingArea, Bounds).Width >= 100 &&
            Rectangle.Intersect(s.WorkingArea, Bounds).Height >= 100))
            throw new InvalidOperationException($"Tray restored a taskbar entry but left the window off screen: {Bounds}");
        lines.Add("PASS tray restore recovers a window outside all current monitor work areas");
        lastWindowBounds = new Rectangle(-32000, -32000, Width, Height);
        Location = lastWindowBounds.Location;
        MinimizeToTray(); RestoreWindow(); Application.DoEvents();
        if (!OnScreen(Bounds)) throw new InvalidOperationException("Tray restore did not recover after the old monitor disappeared");
        lines.Add("PASS restore chooses a current monitor when the previous screen is unavailable");
        for (int i = 0; i < 5; i++)
        {
            WindowState = FormWindowState.Minimized;
            RestoreWindow(); // A restore arriving before the queued minimize callback must win.
            Application.DoEvents();
            if (!Visible || !Native.IsWindowVisible(Handle) || Native.IsIconic(Handle) || tray.Visible)
                throw new InvalidOperationException("A pending minimize hid a newly restored window");
        }
        lines.Add("PASS immediate restore wins over a pending minimize-to-tray callback");
        using (var dialog = new AuxiliaryWindow("恢复测试", 470))
        {
            auxiliary = dialog;
            try
            {
                dialog.Show(this); dialog.Location = new Point(-32000, -32000);
                MinimizeToTray(); RestoreWindow(); Application.DoEvents();
                if (!Native.IsWindowVisible(dialog.Handle) || Native.IsIconic(dialog.Handle) || !OnScreen(dialog.Bounds))
                    throw new InvalidOperationException("Tray restore left the owned dialog hidden or off screen");
            }
            finally { auxiliary = null; dialog.Close(); }
        }
        lines.Add("PASS tray restore also recovers an open owned dialog");
        File.WriteAllLines(reportPath, lines);
    }

    internal void VerifyTrayLifecycle(string reportPath)
    {
        var lines = new List<string>();
        using (var preparation = new CancellationTokenSource())
        {
            operation = preparation;
            busy = connectingRecorder = true;
            UpdateDeviceCard();
            if (!recordingButton.Enabled || recordingButton.Text != "取消准备" ||
                recordingButton.Glyph != "\uE711" || !trayStopRecording.Available)
                throw new InvalidOperationException("Recorder preparation cannot be cancelled");
            recordingButton.PerformClick();
            if (!preparation.IsCancellationRequested) throw new InvalidOperationException("Recording preparation was not cancelled");
            busy = connectingRecorder = false;
            operation = null;
            UpdateDeviceCard();
            if (trayStopRecording.Available || recordingButton.Text != "录屏" || recordingButton.Danger ||
                recordingButton.Glyph != "\uE714" || recordingButton.Subtitle != "保存为 MP4")
                throw new InvalidOperationException("Stopping controls persisted after cancellation");
            lines.Add("PASS recording preparation can be cancelled and resets both stop controls");
        }
        timer.Start();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        operation = pending;
        for (int i = 0; i < 10; i++)
        {
            Close(); Application.DoEvents();
            if (IsDisposed || Visible || !tray.Visible || closing || !timer.Enabled || pending.IsCancellationRequested)
                throw new InvalidOperationException("X did not preserve the running guardian in the tray");
            trayMenu.Items[0].PerformClick(); Application.DoEvents();
            if (!Visible || tray.Visible || WindowState != FormWindowState.Normal || IsDisposed)
                throw new InvalidOperationException("Tray open did not restore the main window");
        }
        lines.Add("PASS 10 X -> tray -> restore cycles keep timer and pending operation alive");
        Close(); Application.DoEvents();
        if (IsDisposed || Visible || !tray.Visible || lifetime.IsCancellationRequested)
            throw new InvalidOperationException("User close must hide instead of terminating the application");
        trayMenu.Items[0].PerformClick();
        WindowState = FormWindowState.Minimized; Application.DoEvents();
        if (IsDisposed || Visible || !tray.Visible || !timer.Enabled)
            throw new InvalidOperationException("Minimize did not preserve the background guardian");
        trayMenu.Items[0].PerformClick();
        lines.Add("PASS user close and minimize keep the application running; tray open restores it");
        using (var shutdown = new MainForm(Path.Combine(Path.GetDirectoryName(reportPath)!, "shutdown-test-state"), true))
        {
            var closingArgs = new FormClosingEventArgs(CloseReason.WindowsShutDown, false);
            shutdown.OnFormClosing(closingArgs);
            if (closingArgs.Cancel || !shutdown.closing || !shutdown.lifetime.IsCancellationRequested)
                throw new InvalidOperationException("Windows shutdown was intercepted as a tray minimize");
        }
        lines.Add("PASS Windows shutdown follows the real exit path");
        trayMenu.Opacity = 0;
        trayMenu.Show(this, new Point(20, 20));
        trayMenu.Items[^1].PerformClick();
        if (IsDisposed) throw new InvalidOperationException("Tray exit disposed the owner before the menu click finished");
        trayMenu.Close(ToolStripDropDownCloseReason.ItemClicked); Application.DoEvents();
        if (!IsDisposed || !pending.IsCancellationRequested || !trayMenu.IsDisposed)
            throw new InvalidOperationException("Explicit tray exit did not cancel operations and dispose resources");
        lines.Add("PASS explicit tray exit is deferred safely and cleans up operations and resources");
        File.WriteAllLines(reportPath, lines);
    }
}
