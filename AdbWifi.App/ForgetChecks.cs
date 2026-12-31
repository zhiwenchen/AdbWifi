using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    internal async Task VerifyForgetDevice(string reportPath)
    {
        const string oldAddress = "192.0.2.10:5555";
        var profile = new Profile("TEST-PHONE", "", "Delete test phone", oldAddress, "", true, "xiaomi");
        settings.Profile = profile; SetAutoReconnect(true);
        var fake = new ForgetTestAdb();
        CreateManager(Path.Combine(storage.DirectoryPath, "test-adb.exe"), fake);
        devices.Items.Clear();
        devices.Items.AddRange([new Device(oldAddress, "offline", "Delete test phone", false), new Device("TEST-PHONE", "device", "Delete test phone", true)]);
        devices.SelectedIndex = 0; UpdateDeviceCard();
        if (!forgetDevice.Visible || !forgetDevice.Enabled) throw new InvalidOperationException("Offline saved device has no delete action");
        forgetDevice.PerformClick();
        while (busy) { await Task.Delay(10); Application.DoEvents(); }
        if (Manager.Current is not null || settings.Profile is not null || settings.AutoReconnect || address.Length > 0)
            throw new InvalidOperationException("Delete did not clear the saved record and retries");
        await RefreshDevices(default);
        if (devices.Items.Cast<Device>().Any(d => d.Serial == oldAddress)) throw new InvalidOperationException("Deleted stale endpoint reappeared after refresh");
        if (!devices.Items.Cast<Device>().Any(d => d.Usb)) throw new InvalidOperationException("USB transport must remain available for reconnecting");
        var loaded = storage.Load();
        if (loaded.Profile is not null || loaded.AutoReconnect || !loaded.RemovedEndpoints.Contains(oldAddress))
            throw new InvalidOperationException("Deletion did not survive configuration reload");
        if (fake.Commands.Any(a => a[0] == "connect") || fake.Commands.Where(a => a[0] == "disconnect").Any(a => a.Length != 2 || a[1] != oldAddress))
            throw new InvalidOperationException("Deletion touched another target or restarted a connection");
        File.WriteAllLines(reportPath, [
            "PASS offline saved device has a delete button",
            "PASS delete stops retries and clears address and profile",
            "PASS stale ADB endpoint remains hidden after refresh",
            "PASS USB phone stays available for reconnecting",
            "PASS configuration reload preserves deletion",
            "PASS only the target wireless endpoint was disconnected"]);
    }

    private sealed class ForgetTestAdb : IAdb
    {
        internal List<string[]> Commands { get; } = [];
        public Task<CommandResult> RunAsync(IReadOnlyList<string> args, CancellationToken token, int timeoutSeconds = 8, string? input = null)
        {
            token.ThrowIfCancellationRequested(); Commands.Add(args.ToArray());
            return Task.FromResult(new CommandResult(0, args[0] switch
            {
                "devices" => "192.0.2.10:5555 offline\nTEST-PHONE device model:Test usb:1",
                "-s" => args.Contains("ro.serialno") ? "TEST-PHONE" : "xiaomi", _ => "disconnected"
            }));
        }
    }
}
