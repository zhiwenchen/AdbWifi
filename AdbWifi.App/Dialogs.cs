using System.Diagnostics;
using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed class AuxiliaryWindow : ModernWindow
{
    private readonly Dictionary<Control, Rectangle> design = [];
    private int logicalHeight;
    private bool resizing;

    public AuxiliaryWindow(string title, int height, int headingWidth = 550)
    {
        Text = "ADB Wi-Fi · " + title; logicalHeight = height;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        Icon = AppArtwork.Icon();
        StartPosition = FormStartPosition.CenterParent;
        var heading = Theme.Label(title, 24, bold: true);
        heading.SetBounds(30, 10, headingWidth, 40); Controls.Add(heading);
        KeyPreview = true; KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        DpiChanged += (_, _) => BeginInvoke(ResizeContent);
    }
    internal void ResetDesign()
    {
        foreach (var (c, rect) in design) c.Bounds = rect;
    }
    internal void Fit(int height = 0)
    {
        if (height > 0) logicalHeight = height;
        foreach (Control c in Controls) design[c] = c.Bounds;
        ResizeContent();
    }
    protected override void OnLoad(EventArgs e)
    {
        ResizeContent();
        base.OnLoad(e);
    }
    private void ResizeContent()
    {
        if (resizing || IsDisposed || design.Count == 0) return;
        resizing = true;
        var area = Screen.FromControl(this).WorkingArea;
        float s = Math.Min(DeviceDpi / 96f, Math.Min((area.Width - 32) / 620f, (area.Height - Height + ClientSize.Height - 22) / (float)logicalHeight));
        int U(int n) => (int)Math.Round(n * s);
        SuspendLayout();
        try
        {
            ClientSize = new Size(U(620), U(logicalHeight));
            ScaleFonts(this, s);
            foreach (var (c, r) in design) c.SetBounds(U(r.X), U(r.Y), U(r.Width), U(r.Height));
            if (Visible) Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
                Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        }
        finally { ResumeLayout(); resizing = false; }
    }
}

internal sealed partial class MainForm
{
    private void OpenPairing() => ShowAuxiliary(() => BuildPairing());
    private void OpenSettings() => ShowAuxiliary(BuildSettings);
    private void OpenDetails() => ShowAuxiliary(BuildDetails);
    private void ShowAuxiliary(Func<Form> factory)
    {
        if (auxiliary is { IsDisposed: false }) { auxiliary.Activate(); return; }
        using var dialog = factory(); auxiliary = dialog;
        try { dialog.ShowDialog(this); }
        finally { auxiliary = null; actionButtons.RemoveAll(b => b.IsDisposed); }
    }
    private static void AddLabel(Form dialog, string text, int y, Color? color = null, int height = 23, int width = 554)
    {
        var label = Theme.Label(text, 13, color ?? Theme.Muted); label.SetBounds(32, y, width, height); dialog.Controls.Add(label);
    }
    private Form BuildPairing(bool initialPair = false, bool initialQr = true)
    {
        var dialog = new AuxiliaryWindow("无线连接", 670);
        var qrTab = new ModernButton { Text = "扫码连接", Selected = true };
        var pairTab = new ModernButton { Text = "配对码" };
        var directTab = new ModernButton { Text = "直接连接" };
        qrTab.SetBounds(32, 64, 170, 40); pairTab.SetBounds(216, 64, 170, 40); directTab.SetBounds(400, 64, 186, 40);
        var connectLabel = Theme.Label("连接地址", 13, Theme.Muted); connectLabel.SetBounds(32, 128, 554, 25);
        var connect = new TextField("手机无线调试首页的 IP:端口"); connect.SetBounds(32, 161, 554, 46); connect.Input.Text = address;
        var pairLabel = Theme.Label("配对地址", 13, Theme.Muted); pairLabel.SetBounds(32, 224, 370, 25);
        var codeLabel = Theme.Label("配对码", 13, Theme.Muted); codeLabel.SetBounds(430, 224, 155, 25);
        var pair = new TextField("配对弹窗中的 IP:端口"); pair.SetBounds(32, 259, 382, 46);
        var secret = new TextField("6 位数字", true); secret.SetBounds(430, 259, 156, 46); secret.Input.MaxLength = 6;
        var helper = Theme.Label("", 13, Theme.Muted); helper.SetBounds(32, 330, 554, 54);
        var error = Theme.Label("", 13, Theme.Danger); error.TextAlign = ContentAlignment.TopLeft;
        var submit = new ModernButton { Text = "连接设备", Primary = true }; submit.SetBounds(414, 422, 172, 46);
        var cancelPair = new ModernButton { Text = "取消" }; cancelPair.SetBounds(315, 422, 86, 46);
        var qr = new QrView(); qr.SetBounds(166, 131, 288, 288);
        var qrHelper = Theme.Label("用手机“无线调试”里的扫码功能扫描", 14, Theme.Text); qrHelper.SetBounds(32, 437, 554, 30); qrHelper.TextAlign = ContentAlignment.MiddleCenter;
        var qrProgress = Theme.Label("等待手机扫码…", 14, Theme.Muted); qrProgress.SetBounds(32, 480, 554, 38); qrProgress.TextAlign = ContentAlignment.MiddleCenter;
        var qrRefresh = new ModernButton { Text = "刷新二维码" }; qrRefresh.SetBounds(32, 540, 170, 44);
        var qrClose = new ModernButton { Text = "关闭" }; qrClose.SetBounds(458, 540, 128, 44); qrClose.Click += (_, _) => dialog.Close();
        dialog.Controls.AddRange([qrTab, pairTab, directTab, connectLabel, connect, pairLabel, codeLabel, pair, secret, helper, error, submit, cancelPair, qr, qrHelper, qrProgress, qrRefresh, qrClose]);
        connect.Input.AccessibleName = "连接地址"; pair.Input.AccessibleName = "配对地址"; secret.Input.AccessibleName = "配对码";
        string mode = initialQr ? "qr" : initialPair ? "code" : "direct";
        bool switching = false, formClosed = false;
        Task qrTask = Task.CompletedTask;
        CancellationTokenSource? qrCancel = null;
        qr.SetPayload(new QrPairingSession().Payload);
        async Task StopQr()
        {
            qrCancel?.Cancel();
            await qrTask;
            qrCancel?.Dispose(); qrCancel = null;
            qrTask = Task.CompletedTask;
        }
        void ApplyMode(string value)
        {
            dialog.ResetDesign(); mode = value;
            bool scan = value == "qr", pairing = value == "code";
            qrTab.Selected = scan; pairTab.Selected = pairing; directTab.Selected = value == "direct";
            qrTab.Invalidate(); pairTab.Invalidate(); directTab.Invalidate();
            connectLabel.Visible = connect.Visible = helper.Visible = error.Visible = submit.Visible = cancelPair.Visible = !scan;
            pairLabel.Visible = codeLabel.Visible = pair.Visible = secret.Visible = pairing;
            qr.Visible = qrHelper.Visible = qrProgress.Visible = qrRefresh.Visible = qrClose.Visible = scan;
            helper.Top = pairing ? 330 : 227; submit.Top = cancelPair.Top = pairing ? 434 : 297;
            error.SetBounds(32, pairing ? 397 : 287, 260, 70);
            helper.Text = pairing ? "配对地址和配对码来自手机的配对弹窗。连接端口与配对端口不同。" : "打开手机的无线调试，填入连接地址。";
            submit.Text = pairing ? "配对并连接" : "连接设备"; error.Text = "";
            dialog.AcceptButton = scan ? qrRefresh : submit;
            dialog.Fit(scan ? 616 : pairing ? 516 : 366);
        }
        async Task Listen(QrPairingSession session, CancellationToken cancelToken)
        {
            bool success = false;
            await Work(async ct =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, cancelToken);
                await Manager.ConnectQrAsync(session, message => { if (!formClosed && mode == "qr") qrProgress.Text = message; }, linked.Token);
                SetAutoReconnect(true); success = true;
            }, silentCancellation: true);
            if (formClosed || cancelToken.IsCancellationRequested) return;
            if (success) dialog.Close();
            else { qrProgress.Text = "连接未完成，请刷新二维码重试"; tips.SetToolTip(qrProgress, lastStatus.Detail); }
        }
        async Task StartQr()
        {
            await StopQr();
            if (formClosed) return;
            var session = new QrPairingSession(); qr.SetPayload(session.Payload);
            qrProgress.Text = "等待手机扫码…";
            if (offline) return;
            if (manager is null) { qrProgress.Text = "请先在设置中选择 ADB"; return; }
            qrCancel = new CancellationTokenSource();
            qrTask = Listen(session, qrCancel.Token);
        }
        async Task SelectMode(string value)
        {
            if (switching || formClosed) return;
            switching = true;
            try { await StopQr(); if (formClosed) return; ApplyMode(value); if (value == "qr") await StartQr(); }
            finally { switching = false; }
        }
        qrTab.Click += async (_, _) => await SelectMode("qr");
        pairTab.Click += async (_, _) => await SelectMode("code");
        directTab.Click += async (_, _) => await SelectMode("direct");
        qrRefresh.Click += async (_, _) =>
        {
            if (switching) return; switching = true; qrRefresh.Enabled = false;
            try { await StartQr(); } finally { switching = false; if (!formClosed) qrRefresh.Enabled = true; }
        };
        cancelPair.Click += (_, _) => { if (busy) operation?.Cancel(); else dialog.Close(); };
        submit.Click += async (_, _) =>
        {
            if (busy) return;
            submit.Enabled = qrTab.Enabled = directTab.Enabled = pairTab.Enabled = false; submit.Text = "连接中…"; error.Text = "";
            bool success = false;
            try
            {
                await Work(async ct =>
                {
                    address = connect.Input.Text.Trim();
                    await Manager.ConnectManualAsync(address, mode == "code" ? pair.Input.Text.Trim() : null, mode == "code" ? secret.Input.Text.Trim() : null, ct);
                    SetAutoReconnect(true); success = true;
                });
                if (formClosed) return;
                if (success) dialog.Close();
                else { error.Text = "连接未完成，请检查手机端口和授权。"; tips.SetToolTip(error, lastStatus.Detail); }
            }
            finally
            {
                if (!formClosed) { secret.Input.Clear(); submit.Enabled = qrTab.Enabled = directTab.Enabled = pairTab.Enabled = true; submit.Text = mode == "code" ? "配对并连接" : "连接设备"; }
            }
        };
        dialog.Shown += async (_, _) => { if (mode == "qr") await StartQr(); };
        dialog.FormClosing += (_, _) => { formClosed = true; qrCancel?.Cancel(); if (busy) operation?.Cancel(); };
        dialog.FormClosed += async (_, _) => await StopQr();
        ApplyMode(mode); return dialog;
    }
    private Form BuildSettings()
    {
        var dialog = new AuxiliaryWindow("设置", 606);
        AddLabel(dialog, "ADB 路径", 121, Theme.Text, width: 112);
        var path = new TextField("自动查找 adb.exe"); path.SetBounds(154, 114, 338, 38); path.Input.Text = adbPath; path.Input.ReadOnly = true;
        var browse = ActionButton("更换", async ct =>
        {
            using var picker = new OpenFileDialog { Title = "选择 adb.exe", Filter = "ADB|adb.exe", CheckFileExists = true };
            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
            if (manager is not null) await manager.PauseAsync(false, ct);
            CreateManager(picker.FileName); path.Input.Text = adbPath; tips.SetToolTip(path.Input, adbPath);
            await CheckAdb(ct); await RefreshDevices(ct); await Manager.TickAsync(ct);
        });
        browse.SetBounds(504, 114, 82, 38);
        tips.SetToolTip(path.Input, adbPath);
        AddLabel(dialog, "scrcpy 路径", 177, Theme.Text, width: 112);
        var mirrorPath = new TextField("选择 scrcpy.exe"); mirrorPath.SetBounds(154, 170, 338, 38);
        mirrorPath.Input.Text = File.Exists(ScrcpyPath) ? ScrcpyPath : "";
        mirrorPath.Input.ReadOnly = true;
        var browseMirror = new ModernButton { Text = "更换" }; browseMirror.SetBounds(504, 170, 82, 38);
        browseMirror.Click += (_, _) => { if (PickScrcpy(dialog) is { } selected) { mirrorPath.Input.Text = selected; tips.SetToolTip(mirrorPath.Input, selected); } };
        tips.SetToolTip(mirrorPath.Input, mirrorPath.Input.Text);
        AddLabel(dialog, "自动重连", 58, Theme.Text, width: 460);
        AddLabel(dialog, $"插入 USB 或切回窗口时检查连接，后台最多重试 {ConnectionManager.MaxRecoveryAttempts} 次。", 82, width: 480);
        var reconnectToggle = new ModernToggle { Name = "AutoReconnect", AccessibleName = "自动重连", Checked = settings.AutoReconnect };
        reconnectToggle.SetBounds(540, 67, 46, 28);
        reconnectToggle.CheckedChanged += (_, _) => SetAutoReconnect(reconnectToggle.Checked);
        AddLabel(dialog, "USB 转无线端口", 234, Theme.Text, width: 150);
        var box = new TextField("5555"); box.SetBounds(466, 228, 120, 36); box.Input.Text = fixedPort.ToString(); box.Input.MaxLength = 5;
        var portHint = Theme.Label("固定端口仅用于可信局域网", 12, Theme.Muted); portHint.SetBounds(195, 235, 260, 23);
        dialog.Controls.Add(portHint);
        var appearance = Theme.Label("外观", 18, Theme.Text, true); appearance.SetBounds(30, 276, 136, 32);
        dialog.Controls.Add(appearance);
        var choices = new List<(ModernButton Button, Func<bool> Active)>();
        void RefreshChoices()
        {
            foreach (var (button, active) in choices)
            {
                button.Selected = active();
                if (button.Name is "ChoiceClear" or "ChoiceSoft" or "ChoiceBalanced")
                    button.Enabled = Theme.Material != 1;
                button.TextColor = button.Selected ? Theme.Accent : Theme.Text;
                button.Invalidate();
            }
        }
        void Options(string name, int top, (string Key, string Title)[] options, Func<string?> get, Action<string> set)
        {
            AddLabel(dialog, name, top + 5, Theme.Text, width: 100);
            int w = 440 / options.Length;
            int i = 0;
            foreach (var (key, title) in options)
            {
                var button = new ModernButton { Text = title, Name = "Choice" + key, AccessibleName = name + " " + title };
                button.SetBounds(154 + i++ * w, top, w - 8, 34);
                choices.Add((button, () => get() == key));
                button.Click += (_, _) => { set(key); ApplyAppearance(dialog, true); RefreshChoices(); };
                dialog.Controls.Add(button);
            }
        }
        Options("主题", 318, [("System", "跟随系统"), ("Light", "浅色"), ("Dark", "深色")],
            () => settings.ThemeMode, value => settings.ThemeMode = value);
        Options("窗口材质", 362, [("Acrylic", "亚克力"), ("Mica", "Mica"), ("MicaAlt", "Mica Alt"), ("Solid", "纯色")],
            () => settings.Material, value => settings.Material = value);
        Options("背景着色", 406, [("Clear", "清透"), ("Balanced", "均衡"), ("Soft", "柔和")],
            () => settings.Tint, value => settings.Tint = value);
        Options("强调色", 450, [("Blue", "冰蓝"), ("Teal", "青绿"), ("Violet", "紫罗兰")],
            () => settings.Accent, value => settings.Accent = value);
        RefreshChoices();
        AddLabel(dialog, "界面动画", 499, Theme.Text, width: 185);
        var animations = new ModernToggle { Name = "Animations", AccessibleName = "界面动画", Checked = settings.Animations };
        animations.SetBounds(540, 498, 46, 28);
        animations.CheckedChanged += (_, _) => { settings.Animations = animations.Checked; ApplyAppearance(dialog, true); };
        var reset = new ModernButton { Name = "ResetAppearance", Text = "恢复默认外观", Quiet = true };
        reset.SetBounds(308, 546, 132, 38);
        reset.Click += (_, _) =>
        {
            settings.ThemeMode = "System"; settings.Material = "Acrylic"; settings.Accent = "Blue"; settings.Tint = "Balanced";
            settings.Animations = animations.Checked = true;
            ApplyAppearance(dialog, true); RefreshChoices();
        };
        var done = new ModernButton { Text = "完成", Primary = true }; done.SetBounds(458, 546, 128, 38);
        var version = Theme.Label("版本号 v" + Application.ProductVersion.Split('+')[0], 13, Theme.Muted);
        version.Name = "AppVersion"; version.SetBounds(32, 553, 240, 24);
        done.Click += (_, _) =>
        {
            if (!int.TryParse(box.Input.Text, out int value) || value is < 1024 or > 65535)
            { portHint.Text = "端口请输入 1024–65535 之间的数字。"; portHint.ForeColor = Theme.Danger; box.Input.Focus(); return; }
            fixedPort = settings.FixedPort = value; Save(); dialog.Close();
        };
        dialog.Controls.AddRange([path, browse, mirrorPath, browseMirror, reconnectToggle, animations, reset, box, done, version]);
        box.Input.AccessibleName = "USB 转无线端口";
        path.Input.AccessibleName = "ADB 路径"; mirrorPath.Input.AccessibleName = "scrcpy 路径";
        dialog.AcceptButton = done; dialog.Fit(); return dialog;
    }
    private Form BuildDetails()
    {
        var dialog = new AuxiliaryWindow("连接详情", 546, 375);
        var p = manager?.Current ?? settings.Profile;
        if (p is not null && adbPath.Length > 0)
        {
            var copy = new ModernButton { Text = "复制连接命令", Name = "CopyCommand", Glyph = "\uE8C8" };
            copy.SetBounds(425, 14, 161, 36);
            tips.SetToolTip(copy, "复制在 PowerShell 中打开此手机终端的 adb shell 命令");
            copy.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText($"& '{adbPath.Replace("'", "''")}' -s '{p.Endpoint.Replace("'", "''")}' shell");
                    copy.Text = "已复制命令";
                }
                catch (System.Runtime.InteropServices.ExternalException) { copy.Text = "复制失败，重试"; }
            };
            dialog.Controls.Add(copy);
        }
        AddLabel(dialog, $"设备    {p?.DisplayName ?? "未连接"}", 68, Theme.Text);
        AddLabel(dialog, $"地址    {p?.Endpoint ?? "—"}    ·    序列号  {p?.Serial ?? "—"}", 97);
        var message = Theme.Label(lastStatus.Detail, 13, Theme.Muted); message.SetBounds(32, 131, 554, 58); message.TextAlign = ContentAlignment.TopLeft;
        dialog.Controls.Add(message);
        var logSurface = new Surface { Fill = Theme.Background, Radius = 12 }; logSurface.SetBounds(32, 202, 554, 246);
        dialog.Controls.Add(logSurface);
        logs.Font = new Font("Consolas", 14, GraphicsUnit.Pixel);
        logs.SetBounds(45, 215, 528, 220); dialog.Controls.Add(logs); logs.BringToFront();
        var retry = ActionButton("立即重连", Retry); retry.SetBounds(32, 476, 128, 42);
        var remove = new ModernButton { Text = "删除设备", TextColor = Theme.Danger, Enabled = p is not null && !busy };
        remove.SetBounds(172, 476, 110, 42);
        remove.Click += async (_, _) => { SetAutoReconnect(false); await Work(ForgetDevice); if (settings.Profile is null) dialog.Close(); };
        actionButtons.Add(remove);
        var report = ActionButton("导出诊断", Diagnostics); report.SetBounds(294, 476, 138, 42);
        var folder = ActionButton("日志文件夹", OpenLogs); folder.SetBounds(444, 476, 142, 42);
        dialog.Controls.AddRange([retry, remove, report, folder]);
        dialog.FormClosed += (_, _) => dialog.Controls.Remove(logs);
        dialog.Fit(); return dialog;
    }
    private async Task Diagnostics(CancellationToken ct)
    {
        var adb = new AdbProcess(adbPath, storage.Log);
        var report = new System.Text.StringBuilder($"ADB Wi-Fi {Application.ProductVersion}\n时间：{DateTimeOffset.Now:O}\nADB：{adbPath}\n目标：{settings.Profile}\n");
        report.AppendLine("\n> 独立 mDNS 发现（实际连接使用此结果）");
        foreach (var service in await discovery.DiscoverAsync(ct)) report.AppendLine($"{service.Name} {service.Kind} {service.Endpoint}");
        report.AppendLine("\n以下 ADB mDNS 输出仅用于诊断对比。");
        foreach (var args in new string[][] { ["version"], ["server-status"], ["devices", "-l"], ["mdns", "check"], ["mdns", "services"] })
        {
            try { report.AppendLine("\n> adb " + string.Join(' ', args)).AppendLine((await adb.RunAsync(args, ct)).Output); }
            catch (TimeoutException e) { report.AppendLine(e.Message); }
        }
        string path = Path.Combine(storage.DirectoryPath, "diagnostic-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
        await File.WriteAllTextAsync(path, report.ToString(), ct); storage.Log("诊断已保存：" + path);
        Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { path }, UseShellExecute = true });
    }
    private Task OpenLogs(CancellationToken ct)
    { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { storage.DirectoryPath }, UseShellExecute = true }); return Task.CompletedTask; }
}
