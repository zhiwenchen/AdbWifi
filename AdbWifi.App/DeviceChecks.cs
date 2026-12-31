using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    internal void PreviewDeviceMenu(string path, bool dark)
    {
        PreviewTheme(dark ? "Dark" : "Light");
        ApplyDeviceSnapshot([
            new Device("USB-TEST-01", "device", "23116PN5BC", true, "xiaomi"),
            new Device("192.0.2.10:5555", "device", "23116PN5BC", false, "xiaomi"),
            new Device("USB-TEST-02", "unauthorized", "Galaxy S24", true, "samsung"),
            new Device("USB-TEST-03", "offline", "Android Debug Device With An Extremely Long Model Name", true)
        ], true);
        ShowDevices();
        Application.DoEvents();
        using var image = new Bitmap(deviceMenu.Width, deviceMenu.Height);
        deviceMenu.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
        image.Save(path);
        deviceMenu.Close();
    }

    internal async Task VerifyDeviceFiltering(string reportPath)
    {
        var fake = new DeviceListTestAdb();
        var target = new Profile("PHONE-A", "", "Test phone", "192.0.2.10:5555", "", true);
        settings.Profile = target;
        CreateManager(Path.Combine(storage.DirectoryPath, "test-adb.exe"), fake);
        await RefreshDevices(default);
        if (devices.Items.Count != 2 || devices.Items.Cast<Device>().Any(d => !d.Usb && d.Serial != target.Endpoint))
            throw new InvalidOperationException("Unrelated network / emulator devices leaked into the UI");
        deviceMenu.Opacity = 0;
        ShowDevices(); Application.DoEvents();
        var entries = deviceMenu.Items.Cast<ToolStripItem>().Where(i => i.Tag is Device).ToArray();
        if (entries.Length != 2 || entries.Any(i => i.Text?.Contains("login", StringComparison.OrdinalIgnoreCase) == true))
            throw new InvalidOperationException("Device picker displayed a login prompt or unrelated entry");
        if (deviceMenu.Items.Count != 2 || !refresh.Visible || refresh.Parent != this || refresh.Text != "刷新设备")
            throw new InvalidOperationException("Refresh must be accessible outside the device list");
        var wireless = entries.Cast<DeviceMenuItem>().Single(i => i.Checked);
        if (wireless.Tag is not Device { Usb: false } || !wireless.ToolTipText!.Contains(target.Endpoint))
            throw new InvalidOperationException("The selected transport does not match the active card");
        wireless.PerformClick();
        if (choosingDevice) throw new InvalidOperationException("Reselecting the current wireless target lost its state");
        deviceMenu.Close(); Application.DoEvents();
        RenderStatus(new("无线已连接", "测试连接"));
        if (primary.Visible || !detailsButton.Visible || !detailsButton.Primary)
            throw new InvalidOperationException("Connected device must offer details instead of copying shell text");
        using (var dialog = BuildDetails())
        {
            dialog.Opacity = 0; dialog.Show(this);
            if (dialog.Controls.Find("CopyCommand", true).SingleOrDefault()?.Text != "复制连接命令")
                throw new InvalidOperationException("Copy command missing in details");
            dialog.Close();
        }
        if (logs.Text.Contains("login with", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Login prompt was used as a device name in logs");
        if (fake.Commands.Any(a => a[0] == "-s" && a[1] is not ("PHONE-A" or "192.0.2.10:5555")))
            throw new InvalidOperationException("Refresh queried an unrelated device");
        File.WriteAllLines(reportPath, [
            "PASS external refresh, current wireless selection and command in details",
            "PASS refresh shows USB and the verified target, hiding shared network and emulator transports",
            "PASS device picker has exactly the two intended transport entries",
            "PASS login prompt never appears as a device name in UI or logs",
            "PASS refresh does not query unrelated transports"]);
    }
    private sealed class DeviceListTestAdb : IAdb
    {
        internal List<string[]> Commands { get; } = [];
        public Task<CommandResult> RunAsync(IReadOnlyList<string> args, CancellationToken token, int timeoutSeconds = 8, string? input = null)
        {
            token.ThrowIfCancellationRequested(); Commands.Add(args.ToArray());
            return Task.FromResult(new CommandResult(0, args[0] == "devices"
                ? "PHONE-A device usb:1 model:Test_Phone\n192.0.2.10:5555 device model:Test_Phone\n192.168.162.123:5555 device model:Nexus_4\n192.0.2.20:5555 offline model:Other\nemulator-5554 device model:Emulator"
                : args.Contains("ro.serialno") ? "PHONE-A" : "login with \"adb shell auth\" to continue."));
        }
    }
}
