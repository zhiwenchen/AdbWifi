using AdbWifi.Core;

namespace AdbWifi.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length == 2 && args[0] == "--export-icon") { AppArtwork.Export(Path.GetFullPath(args[1])); return; }
        bool smoke = args.Length == 2 && args[0].StartsWith("--smoke", StringComparison.Ordinal);
        bool probe = smoke && args[0] == "--smoke-activation-probe";
        Guid previewId = probe ? Guid.Parse(args[1]) : Guid.NewGuid();
        string instance = smoke ? "Local\\AdbWifiStable.Preview." + previewId : "Local\\AdbWifiStable.Desktop";
        using var mutex = new Mutex(false, instance, out bool first);
        if (!first)
        {
            if (!args.Contains("--tray") && !WindowActivation.RequestRestore(instance)) Environment.ExitCode = 1;
            return;
        }
        if (probe) { Environment.ExitCode = 1; return; }
        try
        {
            using var form = new MainForm(smoke ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, args[0] == "--smoke-forget" ? "forget-test-state" : "smoke-state") : null, smoke,
                args.Contains("--tray") || args.Contains("--smoke-tray-startup"));
            using var activation = new WindowActivation(instance, form.RestoreWindow);
            if (smoke)
            {
                string view = args[0] == "--smoke" ? "idle" : args[0][8..];
                if (view is "menu" or "menu-repro" or "forget" or "tray" or "devices" or "install" or "monitor" or "mirror" or "themes" or "media-live") { form.Opacity = 0; form.ShowInTaskbar = false; }
                if (view == "tray-startup")
                {
                    form.Opacity = 0;
                }
                if (view == "glass") form.ActivatePreview = true;
                form.Show(); Application.DoEvents();
                form.SetPreview(view);
                if (view == "glass") { GlassChecks.Run(form, Path.GetFullPath(args[1])); return; }
                if (view == "tray") { form.VerifyTrayLifecycle(Path.GetFullPath(args[1])); return; }
                if (view == "tray-startup") { form.VerifyTrayStartup(Path.GetFullPath(args[1]), previewId); return; }
                if (view is "forget" or "devices" or "install" or "monitor" or "mirror" or "themes" or "media-live")
                {
                    var verification = view switch
                    {
                        "forget" => form.VerifyForgetDevice(Path.GetFullPath(args[1])),
                        "devices" => form.VerifyDeviceFiltering(Path.GetFullPath(args[1])),
                        "install" => form.VerifyApkDrop(Path.GetFullPath(args[1])),
                        "monitor" => form.VerifyAutomaticRefresh(Path.GetFullPath(args[1])),
                        "media-live" => form.VerifyCaptureLive(Path.GetFullPath(args[1])),
                        "themes" => form.VerifyThemes(Path.GetFullPath(args[1])),
                        _ => form.VerifyMirroring(Path.GetFullPath(args[1]))
                    };
                    var deadline = DateTime.UtcNow.AddSeconds(view == "media-live" ? 90 : 15);
                    while (!verification.IsCompleted)
                    {
                        if (DateTime.UtcNow > deadline) throw new TimeoutException($"{view} UI check timed out");
                        Application.DoEvents(); Thread.Sleep(5);
                    }
                    verification.GetAwaiter().GetResult(); return;
                }
                if (view == "qrcode")
                {
                    using var qr = new QrView { Size = new Size(288, 288) };
                    var session = new QrPairingSession(); qr.SetPayload(session.Payload);
                    using var image = new Bitmap(288, 288); qr.DrawToBitmap(image, new Rectangle(0, 0, 288, 288));
                    image.Save(args[1] + ".png");
                    using var writer = new BinaryWriter(File.Create(args[1] + ".rgb"));
                    writer.Write(288); writer.Write(288);
                    for (int y = 0; y < 288; y++) for (int x = 0; x < 288; x++)
                    { var pixel = image.GetPixel(x, y); writer.Write(pixel.R); writer.Write(pixel.G); writer.Write(pixel.B); }
                    // Test-only session, never registered with the pairing workflow.
                    File.WriteAllText(args[1] + ".payload", session.Payload);
                    return;
                }
                if (view is "picker" or "picker-dark")
                {
                    form.PreviewDeviceMenu(Path.GetFullPath(args[1]), view == "picker-dark");
                    return;
                }
                if (view == "menu") { form.VerifyDeviceMenus(Path.GetFullPath(args[1])); return; }
                if (view == "menu-repro") { form.ReproducePreviousMenuFailure(); return; }
                if (view == "repaint")
                {
                    RenderingChecks.Run(form, Path.GetFullPath(args[1]));
                    return;
                }
                if (view == "compact") form.ClientSize = new Size(820, 530);
                using var panel = view is "qr" or "pair" or "pair-new" or "settings" or "details" ? form.OpenPreviewPanel() : null;
                if (panel is not null) { panel.Show(form); Application.DoEvents(); }
                var target = panel ?? form;
                // DrawToBitmap lacks a compositor. Use the same opaque fallback as older Windows.
                ((ModernWindow)target).ApplyBackdrop(1);
                using var bitmap = new Bitmap(target.Width, target.Height);
                target.DrawToBitmap(bitmap, new Rectangle(0, 0, target.Width, target.Height));
                bitmap.Save(Path.GetFullPath(args[1]));
                panel?.Close();
                return;
            }
            if (args.Length == 2 && args[0] == "--capture") form.Ready += () =>
            {
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                bitmap.Save(Path.GetFullPath(args[1]));
            };
            Application.Run(form);
        }
        catch (Exception e)
        {
            Environment.ExitCode = 1;
            if (smoke) File.WriteAllText(args[1] + ".error.txt", e.ToString());
            else MessageBox.Show(e.ToString(), "ADB Wi-Fi 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
