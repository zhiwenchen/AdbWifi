using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    private readonly ModernButton installButton = new() { Text = "安装 APK", Quiet = true };
    private bool installing;
    private string installNotice = "";
    private DateTimeOffset installNoticeUntil;
    private bool installFailed;

    private void InitializeApkInstallation()
    {
        Controls.Add(installButton); actionButtons.Add(installButton);
        tips.SetToolTip(installButton, "可点击选择 APK，也可拖入窗口。应用将安装到当前设备。");
        installButton.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Title = "选择要安装的 APK", Filter = "Android APK|*.apk", Multiselect = true, CheckFileExists = true };
            if (picker.ShowDialog(this) == DialogResult.OK) await InstallDroppedApksAsync(picker.FileNames);
        };
        AttachApkDrop(this);
    }
    private void AttachApkDrop(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += ApkDragEnter;
        control.DragOver += ApkDragEnter;
        control.DragDrop += async (_, args) =>
        {
            if (args.Data?.GetData(DataFormats.FileDrop) is string[] files) await InstallDroppedApksAsync(files);
        };
        foreach (Control child in control.Controls) AttachApkDrop(child);
    }
    private (Device Device, string? ExpectedSerial)? CurrentDeviceTarget()
    {
        if (manager is null) return null;
        var selected = devices.SelectedItem as Device;
        if (choosingDevice)
            return selected is { State: "device" } ? (selected, selected.Usb ? null : manager.Current?.Serial) : null;
        if (Connected && manager.Current is { } profile)
            return (new Device(profile.Endpoint, "device", profile.Model, false, profile.Brand), profile.Serial);
        // An offline Wi-Fi target must not redirect an action to a different USB phone.
        if (manager.Current is not null && selected?.Serial != manager.Current.Serial) return null;
        return selected is { Usb: true, State: "device" } ? (selected, manager.Current?.Serial) : null;
    }
    private void ApkDragEnter(object? sender, DragEventArgs args)
    {
        args.Effect = !busy && !closing && CurrentDeviceTarget() is not null && args.Data?.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0 && files.All(file => File.Exists(file) && Path.GetExtension(file).Equals(".apk", StringComparison.OrdinalIgnoreCase))
            ? DragDropEffects.Copy : DragDropEffects.None;
    }
    private async Task InstallDroppedApksAsync(string[] files)
    {
        if (busy || closing) return;
        var target = CurrentDeviceTarget();
        if (target is null) { SetInstallNotice("请先连接并选择安装设备", true); return; }
        await Work(async ct =>
        {
            installing = true; installFailed = false;
            int completed = 0;
            try
            {
                installNotice = "正在准备安装…"; UpdateDeviceCard();
                await Manager.InstallApksAsync(target.Value.Device, target.Value.ExpectedSerial, files, progress =>
                {
                    if (progress.Completed) completed++;
                    installNotice = $"安装 {progress.Index}/{progress.Count} · {Path.GetFileName(progress.Path)}";
                    UpdateDeviceCard();
                }, ct);
                SetInstallNotice($"✓ 安装完成：{completed} 个 APK", false);
            }
            catch (OperationCanceledException)
            { SetInstallNotice("已停止安装操作，请在手机确认结果", false); storage.Log("已停止等待 APK 安装；已完成的安装不会回滚。"); }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or ArgumentException)
            {
                SetInstallNotice(completed == 0 ? "安装失败，查看详情 ↗" : $"已安装 {completed} 个，其余安装失败 ↗", true);
                storage.Log("APK 安装失败：" + e.Message);
            }
            finally { installing = false; UpdateDeviceCard(); }
        });
        RequestDeviceRefresh();
    }
    private void SetInstallNotice(string text, bool failed)
    { installNotice = text; installFailed = failed; installNoticeUntil = DateTimeOffset.UtcNow.AddSeconds(20); UpdateDeviceCard(); }
    private void UpdateApkInstallationStatus()
    {
        installButton.Enabled = !busy && CurrentDeviceTarget() is not null;
        if (!installing && DateTimeOffset.UtcNow >= installNoticeUntil) return;
        footer.Text = installNotice; footer.ForeColor = installFailed ? Theme.Danger : Theme.Accent;
        if (installing) { primary.Text = "正在安装…"; hint.Text = installNotice; }
        if (installFailed) shortNotice.Text = "安装遇到问题，查看详情 ↗";
    }
}
