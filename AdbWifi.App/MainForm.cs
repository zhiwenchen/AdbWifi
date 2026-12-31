using System.Diagnostics;
using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed partial class MainForm : ModernWindow
{
    private readonly Storage storage;
    private readonly bool offline;
    private readonly Settings settings;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? operation;
    private ConnectionManager? manager;
    private readonly MdnsDiscovery discovery;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly Icon trayIcon = AppArtwork.Icon(SystemInformation.SmallIconSize.Width);
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip deviceMenu = new() { BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Font(14), ShowImageMargin = false };
    private readonly ContextMenuStrip trayMenu = new() { BackColor = Theme.Surface, ForeColor = Theme.Text };
    private readonly ToolTip tips = new();
    private readonly ComboBox devices = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly RichTextBox logs = new() { ReadOnly = true, BackColor = Theme.Background, ForeColor = Theme.Muted,
        BorderStyle = BorderStyle.None, Font = new Font("Consolas", 14, GraphicsUnit.Pixel), DetectUrls = false };
    private readonly Label heading = Theme.Label("我的设备", 25, bold: true);
    private readonly Label toolHeading = Theme.Label("手机工具", 17, bold: true);
    private readonly Surface card = new();
    private readonly PhoneVisual phone = new();
    private readonly Label deviceName = Theme.Label("连接你的 Android", 24, bold: true);
    private readonly Label endpoint = Theme.Label("通过 USB 连接手机，即可开始", 14, Theme.Muted);
    private readonly Surface badge = new() { Radius = 12, Fill = Theme.Raised, Border = false };
    private readonly Label state = Theme.Label("●  等待设备", 13, Theme.Muted);
    private readonly Label hint = Theme.Label("", 13, Theme.Muted);
    private readonly Label footer = Theme.Label("●  等待连接", 12, Theme.Muted);
    private readonly Label shortNotice = Theme.Label("", 12, Theme.Amber);
    private readonly ModernButton primary;
    private readonly ModernButton disconnect;
    private readonly ModernButton cancel;
    private readonly ModernButton switchDevice;
    private readonly ModernButton forgetDevice;
    private readonly ModernButton refresh;
    private readonly ModernButton pairButton;
    private readonly ModernButton settingsButton;
    private readonly ModernButton detailsButton;
    private readonly List<ModernButton> actionButtons = [];
    private LinkStatus lastStatus = new("准备连接", "插入 USB 并在手机上允许调试，随后点击“连接无线”。");
    private string adbPath = "";
    private string address = "";
    private int fixedPort = 5555;
    private bool busy;
    private bool ticking;
    private bool closing;
    private bool exitRequested;
    private bool resourcesDisposed;
    private bool choosingDevice;
    private bool restoringWindow;
    private bool startInTray;
    private Rectangle lastWindowBounds;
    private string? previewView;
    private Form? auxiliary;
    internal event Action? Ready;

    public MainForm(string? stateDirectory = null, bool offline = false, bool startInTray = false)
    {
        this.offline = offline;
        this.startInTray = startInTray;
        storage = new(stateDirectory); settings = storage.Load(); fixedPort = Math.Clamp(settings.FixedPort, 1024, 65535);
        discovery = new(storage.Log);
        Text = "ADB Wi-Fi";
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        float scale = DeviceDpi / 96f;
        SetMinimum(area, scale);
        ClientSize = new Size(Math.Min(area.Width - 32, (int)(836 * scale)), Math.Min(area.Height - 80, (int)(506 * scale)));
        DpiChanged += (_, e) =>
        {
            SetMinimum(Screen.FromRectangle(e.SuggestedRectangle).WorkingArea, e.DeviceDpiNew / 96f);
            BeginInvoke((Action)PerformLayout);
        };
        Icon = AppArtwork.Icon();
        primary = new ModernButton { Text = "连接无线", Primary = true };
        primary.Click += async (_, _) => { if (manager is null) OpenSettings(); else await Work(PrimaryAction); };
        actionButtons.Add(primary);
        disconnect = ActionButton("断开", Disconnect, quiet: true); disconnect.Visible = false;
        cancel = new ModernButton { Text = "取消", Quiet = true, Visible = false };
        cancel.Click += (_, _) => operation?.Cancel();
        switchDevice = new ModernButton { Text = "切换设备", Quiet = true, TextColor = Theme.Muted };
        switchDevice.Click += (_, _) => ShowDevices();
        forgetDevice = new ModernButton { Text = "删除设备", TextColor = Theme.Danger, Visible = false };
        forgetDevice.Click += async (_, _) =>
        {
            SetAutoReconnect(false);
            await Work(ForgetDevice);
        };
        actionButtons.Add(forgetDevice);
        tips.SetToolTip(forgetDevice, "删除此工具保存的连接记录并停止重连，随后可用新地址连接。");
        refresh = ActionButton("刷新设备", RefreshByUser);
        tips.SetToolTip(refresh, "重新读取 USB 和已保存的无线设备");
        pairButton = new ModernButton { Text = "扫码连接", TextColor = Theme.Text };
        pairButton.Click += (_, _) => OpenPairing();
        settingsButton = new ModernButton { Text = "设置", Quiet = true, TextColor = Theme.Muted };
        settingsButton.Click += (_, _) => OpenSettings();
        detailsButton = new ModernButton { Text = "连接详情", Quiet = true };
        detailsButton.Click += (_, _) => OpenDetails();
        settingsButton.Glyph = "\uE713"; refresh.Glyph = "\uE72C"; pairButton.Glyph = "\uED14";
        detailsButton.Glyph = "\uE9D9"; switchDevice.Glyph = "\uE8AB";
        forgetDevice.Glyph = "\uE74D"; forgetDevice.Quiet = true;
        installButton.Glyph = "\uE896"; installButton.Subtitle = "拖入或选择文件";
        mirrorButton.Glyph = "\uE7F4"; mirrorButton.Subtitle = "在电脑上操作";
        screenshotButton.Glyph = "\uE722"; screenshotButton.Subtitle = "保存为 PNG";
        recordingButton.Glyph = "\uE7C8"; recordingButton.Subtitle = "保存为 MP4";
        primary.TabIndex = 0; card.TabIndex = 0;
        Controls.AddRange([heading, toolHeading, refresh, settingsButton, card, pairButton, footer, shortNotice]);
        card.Controls.AddRange([phone, deviceName, endpoint, badge, hint, primary, detailsButton, disconnect, cancel, switchDevice, forgetDevice]);
        badge.Padding = new Padding(14, 2, 14, 2);
        badge.Controls.Add(state); state.Dock = DockStyle.Fill; state.TextAlign = ContentAlignment.MiddleCenter;
        tips.SetToolTip(pairButton, "Android 11 及以上，可通过配对码无线连接。");
        shortNotice.Cursor = Cursors.Hand; shortNotice.Click += (_, _) => OpenDetails();
        trayMenu.ShowImageMargin = false;
        trayMenu.Items.Add("打开 ADB Wi-Fi", null, (_, _) => RestoreWindow());
        trayMenu.Items.Add(trayStopRecording);
        // Leave the native menu loop before disposing its owner and the tray menu.
        trayMenu.Items.Add("退出", null, (_, _) => { if (!closing) BeginInvoke((Action)ExitApplication); });
        tray = new NotifyIcon { Icon = trayIcon, Text = "ADB Wi-Fi", ContextMenuStrip = trayMenu };
        tray.DoubleClick += (_, _) => RestoreWindow();
        Resize += (_, _) =>
        {
            if (restoringWindow || closing) return;
            if (WindowState == FormWindowState.Minimized && IsHandleCreated)
                BeginInvoke((Action)(() => { if (!closing && !restoringWindow && WindowState == FormWindowState.Minimized) MinimizeToTray(); }));
            else RememberWindowBounds();
        };
        LocationChanged += (_, _) => RememberWindowBounds();
        logs.HandleCreated += (_, _) => Native.ProtectEditor(logs);
        storage.Logged += AppendLog;
        timer.Tick += async (_, _) =>
        {
            if (recording is not null) UpdateRecordingIndicator();
            UpdateRetryCountdown();
            await MonitorDevicesAsync(lifetime.Token);
        };
        Shown += async (_, _) =>
        {
            RememberWindowBounds();
            if (this.startInTray) { this.startInTray = false; MinimizeToTray(); }
            string bundledAdb = Path.Combine(BundledToolsDirectory, "adb.exe");
            string path = File.Exists(settings.AdbPath) ? settings.AdbPath :
                AdbProcess.Find() ?? (File.Exists(bundledAdb) ? bundledAdb : "");
            if (offline) { adbPath = path; UpdateDeviceCard(); return; }
            if (path.Length > 0)
            {
                CreateManager(path);
                await Work(async ct => { await CheckAdb(ct); await RefreshDevices(ct); await CheckPendingConnectionAsync(true, ct); });
                nextHeartbeat = DateTimeOffset.UtcNow.AddSeconds(MainWindowForeground ? 30 : 60);
            }
            else RenderStatus(new("需要 ADB", "在设置中选择 Android SDK 的 adb.exe。"));
            timer.Start();
            Ready?.Invoke();
        };
        InitializeDeviceMonitoring();
        InitializeMirroring();
        InitializeScreenCapture();
        InitializeApkInstallation();
        ApplyAppearance();
        fontScale = 0; PerformLayout();
        UpdateDeviceCard();
    }

    private void SetMinimum(Rectangle area, float scale)
    {
        Size requested = SizeFromClientSize(new Size((int)(456 * scale), (int)(470 * scale)));
        MinimumSize = new Size(Math.Min(area.Width, requested.Width), Math.Min(area.Height, requested.Height));
    }
    private float fontScale;
    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (detailsButton is null || installButton.Parent == null || ClientSize.Height < 50 || WindowState == FormWindowState.Minimized) return;
        LayoutDevicePage(DeviceDpi);
    }
    internal void LayoutDevicePage(int dpi)
    {
        float s = Math.Min(dpi / 96f, Math.Min(ClientSize.Width / 456f, ClientSize.Height / 470f));
        if (s <= 0) return;
        if (Math.Abs(fontScale - s) > .01f)
        {
            fontScale = s;
            ScaleFonts(this, s);
            deviceMenu.Font = trayMenu.Font = Theme.Font(14 * s);
        }
        int U(int v) => (int)Math.Round(v * s);
        int w = Math.Min(1040, (int)(ClientSize.Width / s));
        int h = Math.Min(626, (int)(ClientSize.Height / s));
        int ox = (ClientSize.Width - U(w)) / 2, oy = (ClientSize.Height - U(h)) / 2;
        void Place(Control c, int x, int y, int width, int height)
        {
            c.SetBounds((c.Parent == card ? 0 : ox) + U(x), (c.Parent == card ? 0 : oy) + U(y), U(width), U(height));
        }
        bool compact = w < 668;
        int edge = compact ? 16 : 28;
        int width = w - 2 * edge;
        int ch = 222 + (h - 470) / 2;
        int gap = compact ? 8 : 12;
        int settingsWidth = compact ? 68 : 84;
        int tools = w - edge - settingsWidth;
        Place(heading, edge, 12, tools - edge - 240, 44);
        Place(refresh, tools - 232, 16, 108, 36);
        Place(pairButton, tools - 116, 16, 108, 36);
        Place(settingsButton, tools, 16, settingsWidth, 36);
        Place(card, edge, 70, width, ch);
        phone.Visible = !compact;
        int start = compact ? 20 : Math.Min(268, width * 29 / 100);
        Place(phone, 12, 8, compact ? 1 : start - 24, ch - 16);
        Place(badge, start, 19, 126, 28);
        badge.Padding = new Padding(U(12), U(1), U(12), U(1));
        Place(switchDevice, width - 137, 16, 120, 34);
        int dy = (ch - 222) / 2;
        Place(deviceName, start - 2, 53 + dy, width - start - 16, 36);
        Place(endpoint, start, 92 + dy, width - start - 18, 26);
        Place(hint, start, 122 + dy, width - start - 18, 26);
        Place(primary, start, ch - 62, 148, 40);
        Place(detailsButton, start + (detailsButton.Primary ? 0 : 156), ch - 62, detailsButton.Primary ? 148 : 112, 40);
        Place(disconnect, start + 156, ch - 62, 88, 40);
        Place(cancel, start + 156, ch - 62, 88, 40);
        Place(forgetDevice, width - 127, ch - 62, 110, 40);
        int y = 70 + ch;
        Place(toolHeading, edge, y + 13, width - 130, 32);
        int tileWidth = (width - gap * 3) / 4;
        int index = 0;
        foreach (ModernButton button in new[] { installButton, mirrorButton, screenshotButton, recordingButton })
        {
            int x = index * (tileWidth + gap);
            Place(button, edge + x, y + 56, index++ == 3 ? width - x : tileWidth, Math.Min(100, h - y - 106));
        }
        Place(footer, edge, h - 41, width / 2, 28);
        Place(shortNotice, edge + width / 2, h - 41, width / 2, 28);
    }

    internal bool ActivatePreview;
    protected override bool ShowWithoutActivation => offline && !ActivatePreview || base.ShowWithoutActivation;

    private ModernButton ActionButton(string text, Func<CancellationToken, Task> action, bool primary = false, bool quiet = false)
    {
        var b = new ModernButton { Text = text, Primary = primary, Quiet = quiet, Enabled = !busy };
        b.Click += async (_, _) => await Work(action); actionButtons.Add(b); return b;
    }
    private ConnectionManager Manager => manager ?? throw new IOException("请先在设置中选择 adb.exe。");
    private void SetAutoReconnect(bool enabled)
    {
        if (manager is not null)
        {
            manager.Enabled = enabled;
            settings.ReconnectPaused = manager.RetryPaused;
            if (enabled && !settings.AutoReconnect) nextHeartbeat = default;
        }
        if (settings.AutoReconnect == enabled) return;
        settings.AutoReconnect = enabled;
        Save();
        UpdateDeviceCard();
    }

    private void CreateManager(string path, IAdb? backend = null)
    {
        attachedUsb = null;
        foregroundRequested = false;
        nextForegroundCheck = ignoreUsbRestartUntil = default;
        adbPath = settings.AdbPath = Path.GetFullPath(path);
        manager = new(backend ?? new AdbProcess(adbPath, storage.Log), storage.Log, settings.Profile,
            backend as IServiceDiscovery ?? discovery, settings.RemovedEndpoints,
            retryPaused: settings.ReconnectPaused && settings.Profile is not null) { Enabled = settings.AutoReconnect };
        manager.StatusChanged += RenderStatus;
        manager.ProfileChanged += p =>
        {
            var previous = settings.Profile;
            settings.ReconnectPaused = manager.RetryPaused;
            settings.Profile = p; address = p?.Endpoint ?? ""; choosingDevice = false;
            if (p is null) MarkRemoved(previous);
            else
            {
                settings.RemovedEndpoints.Remove(p.Endpoint);
                if (p.ServiceName.Length > 0) settings.RemovedEndpoints.Remove(p.ServiceName + "._adb-tls-connect._tcp");
            }
            PrunePreviousTransports(p);
            Save(); UpdateDeviceCard();
        };
        address = settings.Profile?.Endpoint ?? "";
        if (manager.RetryPaused) RenderStatus(new("重连已暂停", "请确认目标手机后手动点击“重新连接”。"));
        Save(); storage.Log("独立 mDNS 发现已启用；兼容 ADB：" + adbPath); UpdateDeviceCard();
    }
    private async Task Work(Func<CancellationToken, Task> action, bool silentCancellation = false)
    {
        if (busy || closing) return;
        busy = true;
        monitorOperation?.Cancel();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        operation = cts; actionButtons.ForEach(b => b.Enabled = false); UpdateDeviceCard();
        try { while (ticking) await Task.Delay(50, cts.Token); await action(cts.Token); }
        catch (OperationCanceledException) { if (!closing && !silentCancellation) RenderStatus(new("操作已取消", "本次操作已停止。手机已经完成的端口设置可能仍然生效。")); }
        catch (Exception e) { if (!closing) { storage.Log(e.Message); RenderStatus(new("操作未完成", e.Message)); } }
        finally
        {
            operation = null; busy = false;
            if (!closing) { actionButtons.RemoveAll(b => b.IsDisposed); actionButtons.ForEach(b => b.Enabled = true); UpdateDeviceCard(); }
        }
    }
    private void Save()
    {
        try { storage.Save(settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { storage.Log("配置保存失败：" + e.Message); }
    }
    private async Task CheckAdb(CancellationToken ct)
    {
        var adb = new AdbProcess(adbPath, storage.Log);
        var r = await adb.RunAsync(["version"], ct); r.EnsureSuccess(); storage.Log(r.Output);
        var status = await adb.RunAsync(["server-status"], ct); if (status.Ok) storage.Log(status.Output);
    }
    private async Task RefreshByUser(CancellationToken ct)
    {
        refresh.Text = "刷新中…";
        try { await RefreshDevices(ct); }
        finally { if (!closing) refresh.Text = "刷新设备"; }
    }
    private Task RefreshDevices(CancellationToken ct) => RefreshDevices(ct, false);
    private async Task RefreshDevices(CancellationToken ct, bool quiet)
    {
        var list = await Manager.DevicesAsync(ct, quiet ? TimeSpan.FromSeconds(MainWindowForeground ? 30 : 60) : TimeSpan.Zero);
        list = list.Where(d => d.Usb || !settings.RemovedEndpoints.Contains(d.Serial, StringComparer.Ordinal)).ToList();
        DetectUsbArrival(list);
        ApplyDeviceSnapshot(list, quiet);
    }
    private async Task PrimaryAction(CancellationToken ct)
    {
        if (Connected && !choosingDevice) return;
        if (devices.SelectedItem is Device { Usb: true } usb && (choosingDevice || manager?.Current is null))
        {
            SetAutoReconnect(true); await Manager.BootstrapAsync(usb, fixedPort, ct); await RefreshDevices(ct); return;
        }
        if (manager?.Current is not null && !choosingDevice) { await Retry(ct); return; }
        if (devices.SelectedItem is Device { Usb: false } wifi && wifi.Serial.Contains(':'))
        { address = wifi.Serial; await Manager.ConnectManualAsync(address, null, null, ct); SetAutoReconnect(true); return; }
        if (manager is null) { OpenSettings(); return; }
        throw new IOException("请插入 USB、在手机上允许调试，然后刷新设备。也可以通过“无线配对”连接。");
    }
    private async Task Retry(CancellationToken ct) { SetAutoReconnect(true); await Manager.RetryNowAsync(ct); }
    private async Task Disconnect(CancellationToken ct) { SetAutoReconnect(false); await Manager.PauseAsync(true, ct); }
    private async Task ForgetDevice(CancellationToken ct)
    {
        var previous = manager?.Current ?? settings.Profile;
        if (manager is not null) await manager.ForgetAsync(ct);
        settings.Profile = null; address = ""; choosingDevice = false;
        MarkRemoved(previous);
        foreach (var entry in devices.Items.Cast<Device>().Where(d => !d.Usb && previous is not null &&
            (d.Serial == previous.Endpoint || d.Serial == previous.ServiceName + "._adb-tls-connect._tcp")).ToArray()) devices.Items.Remove(entry);
        devices.SelectedItem = devices.Items.Cast<Device>().FirstOrDefault(d => d.Usb && d.State == "device");
        Save(); RenderStatus(new("准备连接", "旧连接记录已删除。选择设备、扫码，或填写新的 IP 地址即可重新连接。"));
        storage.Log("已删除设备连接记录并停止自动重连。");
    }
    private void MarkRemoved(Profile? previous)
    {
        if (previous is not null)
        {
            if (!settings.RemovedEndpoints.Contains(previous.Endpoint)) settings.RemovedEndpoints.Add(previous.Endpoint);
            string alias = previous.ServiceName + "._adb-tls-connect._tcp";
            if (previous.ServiceName.Length > 0 && !settings.RemovedEndpoints.Contains(alias)) settings.RemovedEndpoints.Add(alias);
        }
    }
    private void ShowDevices()
    {
        if (busy || closing) return;
        if (deviceMenu.Visible) { deviceMenu.Close(); return; }
        // The form owns this menu. Closed fires before WinForms finishes hiding it,
        // so disposing it from Closed invalidates a handle still in use by the menu filter.
        foreach (var oldItem in deviceMenu.Items.Cast<ToolStripItem>().ToArray()) oldItem.Dispose();
        deviceMenu.Items.Clear();
        var profile = manager?.Current ?? settings.Profile;
        bool IsTarget(Device d) => profile is not null && !d.Usb &&
            (d.Serial == profile.Endpoint || (profile.ServiceName.Length > 0 && d.Serial == profile.ServiceName + "._adb-tls-connect._tcp"));
        float scale = switchDevice.DeviceDpi / 96f;
        int U(int n) => (int)Math.Round(n * scale);
        var area = Screen.FromControl(switchDevice).WorkingArea;
        deviceMenu.AutoSize = false;
        deviceMenu.Padding = new Padding(0, U(4), 0, U(4));
        foreach (Device d in devices.Items)
        {
            bool current = !choosingDevice && profile is not null ? IsTarget(d) : Equals(devices.SelectedItem, d);
            var item = new DeviceMenuItem(d, current, scale);
            item.Click += (_, _) =>
            {
                if (busy || closing || !devices.Items.Contains(d)) return;
                devices.SelectedItem = d;
                choosingDevice = !IsTarget(d);
                UpdateDeviceCard();
            };
            deviceMenu.Items.Add(item);
        }
        if (deviceMenu.Items.Count == 0) deviceMenu.Items.Add(new DeviceMenuItem(null, false, scale));
        deviceMenu.Size = new Size(Math.Min(U(306), area.Width - U(16)),
            Math.Min(U(60) * deviceMenu.Items.Count + deviceMenu.Padding.Vertical + 2, Math.Min(area.Height - U(24), U(420))));
        deviceMenu.Show(switchDevice, new Point(switchDevice.Width, switchDevice.Height + U(4)), ToolStripDropDownDirection.BelowLeft);
    }
    private bool Connected => lastStatus.State == "无线已连接";
    private void RenderStatus(LinkStatus status)
    {
        if (closing) return;
        if (manager is not null && settings.ReconnectPaused != manager.RetryPaused)
        {
            settings.ReconnectPaused = manager.RetryPaused;
            Save();
        }
        lastStatus = status; UpdateDeviceCard();
    }
    private void UpdateRetryCountdown()
    {
        if (closing || busy || choosingDevice || manager is not { Enabled: true, NextRetryAt: { } due }) return;
        int seconds = Math.Max(0, (int)Math.Ceiling((due - DateTimeOffset.UtcNow).TotalSeconds));
        hint.Text = manager.FailedRecoveryAttempts == 0 ? $"{seconds} 秒后再次检查连接" :
            $"{seconds} 秒后重连 · 第 {manager.FailedRecoveryAttempts + 1}/{ConnectionManager.MaxRecoveryAttempts} 次";
    }
    private void UpdateDeviceCard()
    {
        if (primary is null) return;
        var p = manager?.Current ?? settings.Profile;
        var selected = devices.SelectedItem as Device;
        bool ready = Connected && !choosingDevice;
        bool hasDevice = p is not null || selected is not null;
        string? profileName = p?.DisplayName;
        if (p is not null && p.Brand.Length == 0)
        {
            var known = devices.Items.Cast<Device>().FirstOrDefault(d => d.Brand.Length > 0 && (d.Serial == p.Serial || d.Serial == p.Endpoint));
            if (known is not null) profileName = DeviceNames.Format(known.Brand, p.Model);
        }
        deviceName.Text = choosingDevice ? selected?.DisplayName ?? "选择设备" : profileName ?? selected?.DisplayName ?? "连接你的 Android";
        endpoint.Text = choosingDevice ? (selected?.Usb == true ? "USB 已连接" : selected?.Serial ?? "") : p?.Endpoint ?? (selected is null ? "通过 USB 连接手机，即可开始" : selected.Usb ? "USB 已连接，可以开启无线调试" : selected.Serial);
        string text = ready ? "无线已连接" : choosingDevice ? "准备连接" : lastStatus.State switch
        {
            "准备连接" => hasDevice ? "准备连接" : "等待设备", "操作未完成" => "连接未完成", "操作已取消" => "已取消", _ => lastStatus.State
        };
        Color tone = ready ? Theme.Success : lastStatus.State is "操作未完成" or "需要 ADB" ? Theme.Amber : Theme.Muted;
        state.Text = "●  " + text; state.ForeColor = tone;
        badge.Fill = ready ? Theme.ConnectedFill : Theme.Raised; badge.Invalidate();
        phone.Connected = ready; phone.Invalidate();
        hint.Text = (choosingDevice || p is null) && selected?.State == "unauthorized" ? "请在手机上允许 USB 调试" : "";
        if (hint.Text.Length == 0 && !busy)
            hint.Text = ready ? settings.AutoReconnect ? "自动重连已开启" : "自动重连已关闭" :
                !hasDevice ? "也可以通过右上角的「扫码连接」进行配对" : lastStatus.Detail;
        UpdateRetryCountdown();
        primary.Text = busy ? "处理中…" : manager is null && adbPath.Length == 0 ? "设置 ADB" : p is not null && !choosingDevice ? "重新连接" : "连接无线";
        primary.Glyph = busy ? "" : "\uE701";
        if (detailsButton.Primary != (ready && !busy))
        {
            detailsButton.Primary = ready && !busy;
            detailsButton.Quiet = !detailsButton.Primary;
            detailsButton.Invalidate();
            PerformLayout();
        }
        primary.Visible = !ready || busy;
        detailsButton.Visible = !busy;
        disconnect.Visible = ready && !busy; cancel.Visible = busy;
        switchDevice.Enabled = !busy; pairButton.Enabled = !busy; settingsButton.Enabled = !busy;
        forgetDevice.Visible = p is not null && !choosingDevice;
        footer.Text = ready ? settings.AutoReconnect ? "●  后台守护中" : "●  无线连接正常" : settings.AutoReconnect && p is not null ? "●  正在守护设备" : "●  等待连接";
        footer.ForeColor = ready ? Theme.Success : Theme.Muted;
        if (manager?.RetryPaused == true && !busy && !choosingDevice)
        {
            footer.Text = "自动重连已暂停";
            footer.ForeColor = Theme.Amber;
            hint.Text = "请确认目标手机后点击“重新连接”";
        }
        shortNotice.Text = lastStatus.State == "操作未完成" ? "连接遇到问题，查看详情  ↗" : lastStatus.State == "需要 ADB" ? "需要先设置 ADB 路径  ↗" : "";
        shortNotice.TextAlign = ContentAlignment.MiddleRight;
        UpdateApkInstallationStatus();
        UpdateMirrorStatus();
        UpdateScreenCaptureStatus();
    }
    private void AppendLog(string line)
    {
        if (closing || IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => AppendLog(line)); }
            catch (InvalidOperationException) when (closing || IsDisposed || !IsHandleCreated) { }
            return;
        }
        if (logs.TextLength > 65000) logs.Text = logs.Text[^30000..];
        logs.AppendText(line + Environment.NewLine); logs.SelectionStart = logs.TextLength; logs.ScrollToCaret();
    }
    private void MinimizeToTray()
    {
        if (closing || restoringWindow) return;
        RememberWindowBounds();
        tray.Visible = true;
        Hide();
    }
    private static bool OnScreen(Rectangle bounds) => Screen.AllScreens.Any(s =>
        Rectangle.Intersect(s.WorkingArea, bounds).Width >= 100 && Rectangle.Intersect(s.WorkingArea, bounds).Height >= 100);
    private void RememberWindowBounds()
    {
        if (!restoringWindow && Visible && WindowState == FormWindowState.Normal && OnScreen(Bounds)) lastWindowBounds = Bounds;
    }
    private void EnsureWindowOnScreen()
    {
        if (OnScreen(Bounds)) return;
        if (OnScreen(lastWindowBounds)) { Bounds = lastWindowBounds; return; }
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        int width = Math.Min(Math.Max(Width, MinimumSize.Width), area.Width);
        int height = Math.Min(Math.Max(Height, MinimumSize.Height), area.Height);
        Bounds = new Rectangle(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }
    internal void RestoreWindow()
    {
        if (closing || restoringWindow || IsDisposed || Disposing) return;
        restoringWindow = true;
        try
        {
            startInTray = false;
            Show();
            WindowState = FormWindowState.Normal;
            Native.ShowWindow(Handle, offline ? 4 : 9); // SW_SHOWNOACTIVATE for checks; SW_RESTORE for user actions.
            EnsureWindowOnScreen();
            if (auxiliary is { IsDisposed: false, Visible: true } dialog)
            {
                dialog.WindowState = FormWindowState.Normal;
                if (!OnScreen(dialog.Bounds)) dialog.Location = new Point(Left + (Width - dialog.Width) / 2, Top + (Height - dialog.Height) / 2);
                if (!offline) { dialog.BringToFront(); dialog.Activate(); Native.SetForegroundWindow(dialog.Handle); }
            }
            else if (!offline) { BringToFront(); Activate(); Native.SetForegroundWindow(Handle); }
            tray.Visible = false;
            RequestForegroundCheck();
        }
        finally { restoringWindow = false; RememberWindowBounds(); }
    }
    private async void ExitApplication()
    {
        if (!await StopRecordingAsync() || closing) return;
        exitRequested = true;
        Close();
    }
    internal void SetPreview(string view)
    {
        previewView = view;
        if (view is "connected" or "picker" or "picker-dark")
        {
            settings.Profile = new("preview", "", "23116PN5BC", "192.0.2.10:5555", "", true, "xiaomi");
            manager = new(new DeviceListTestAdb(), storage.Log, settings.Profile, discovery);
            lastStatus = new("无线已连接", "无线通道已通过设备身份验证。");
        }
        UpdateDeviceCard();
    }
    internal Form OpenPreviewPanel() => previewView switch { "qr" => BuildPairing(false, true), "pair" => BuildPairing(false, false), "pair-new" => BuildPairing(true, false), "settings" => BuildSettings(), _ => BuildDetails() };
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        // X, Alt+F4 and the taskbar close action keep the connection guardian
        // alive. Explicit tray exit and Windows shutdown retain normal cleanup.
        if (e.CloseReason == CloseReason.UserClosing && !exitRequested)
        {
            e.Cancel = true;
            MinimizeToTray();
            return;
        }
        if (e.Cancel) return;
        closing = true; timer.Stop(); deviceChangeTimer.Stop(); lifetime.Cancel(); tray.Visible = false; auxiliary?.Close();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !resourcesDisposed)
        {
            resourcesDisposed = true; closing = true; StopMirroring(); FinishRecordingOnClose(); lifetime.Cancel();
            timer.Dispose(); deviceChangeTimer.Dispose(); tray.Dispose(); trayIcon.Dispose(); deviceMenu.Dispose(); trayMenu.Dispose();
            tips.Dispose(); devices.Dispose(); logs.Dispose(); lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
