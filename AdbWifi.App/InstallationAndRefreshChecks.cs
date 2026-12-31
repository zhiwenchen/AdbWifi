using System.IO.Compression;
using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    internal async Task VerifyAutomaticRefresh(string reportPath)
    {
        var fake = new RefreshTestAdb();
        settings.Profile = null; SetAutoReconnect(false);
        CreateManager(Path.Combine(storage.DirectoryPath, "test-adb.exe"), fake);
        if (Controls.Find("AutoReconnect", true).Length != 0)
            throw new InvalidOperationException("Auto reconnect toggle is still on the main form");
        using (var dialog = BuildSettings())
        {
            var toggle = (ModernToggle)dialog.Controls.Find("AutoReconnect", true).Single();
            if (toggle.Checked) throw new InvalidOperationException("Settings ignored the saved auto reconnect preference");
            toggle.Checked = true;
            if (!storage.Load().AutoReconnect || !Manager.Enabled)
                throw new InvalidOperationException("Settings did not enable and save auto reconnect");
            toggle.Checked = false;
            if (storage.Load().AutoReconnect || Manager.Enabled)
                throw new InvalidOperationException("Settings did not disable and save auto reconnect");
        }
        if (deviceNotification == 0) throw new InvalidOperationException("USB device notifications were not registered");
        using (var pendingRefresh = new CancellationTokenSource())
        {
            monitorOperation = pendingRefresh;
            var change = Message.Create(Handle, 0x219, (nint)7, 0);
            WndProc(ref change);
            if (!deviceRefreshRequested || !pendingRefresh.IsCancellationRequested)
                throw new InvalidOperationException("USB device-change message did not interrupt the old refresh and request a new one");
            monitorOperation = null;
        }
        nextHeartbeat = DateTimeOffset.MaxValue;
        await MonitorDevicesAsync(default);
        if (devices.Items.Count != 0) throw new InvalidOperationException("Empty inventory was not applied");
        int idleCommands = fake.Commands.Count;
        for (int i = 0; i < 10; i++) await MonitorDevicesAsync(default);
        if (fake.Commands.Count != idleCommands || nextDeviceRefresh < DateTimeOffset.UtcNow.AddSeconds(25))
            throw new InvalidOperationException("Background scheduler continued polling on each timer tick");
        fake.Inventory = "PHONE-A unauthorized usb:1 model:Test_Phone";
        RequestDeviceRefresh(interruptMonitor: true); await MonitorDevicesAsync(default);
        if (devices.Items.Count != 1 || (devices.SelectedItem as Device)?.State != "unauthorized")
            throw new InvalidOperationException("USB insertion was not refreshed while auto reconnect was off");
        fake.Inventory = "PHONE-A device usb:1 model:Test_Phone";
        RequestDeviceRefresh();
        await MonitorDevicesAsync(default);
        if (!installButton.Enabled) throw new InvalidOperationException("USB authorization did not update install availability");
        choosingDevice = true; fake.Inventory = "";
        RequestDeviceRefresh();
        await MonitorDevicesAsync(default);
        if (devices.Items.Count != 0 || choosingDevice || installButton.Enabled)
            throw new InvalidOperationException("USB removal left a stale selection or active install target");
        fake.Inventory = "PHONE-A device usb:1 model:Test_Phone";
        RequestDeviceRefresh();
        busy = true; await MonitorDevicesAsync(default);
        if (devices.Items.Count != 0) throw new InvalidOperationException("Refresh overlapped a foreground operation");
        busy = false; await MonitorDevicesAsync(default);
        if (devices.Items.Count != 1 || settings.AutoReconnect) throw new InvalidOperationException("Deferred refresh did not resume independently of reconnect");

        const string oldEndpoint = "192.0.2.10:5555", newEndpoint = "192.0.2.20:5555";
        settings.Profile = new("PHONE-A", "", "Test phone", oldEndpoint, "", true);
        CreateManager(Path.Combine(storage.DirectoryPath, "test-adb.exe"), fake);
        devices.Items.Clear(); fake.Inventory = oldEndpoint + " device model:Test_Phone";
        RequestDeviceRefresh();
        await MonitorDevicesAsync(default);
        fake.Inventory = oldEndpoint + " offline\n" + newEndpoint + " device model:Test_Phone";
        await Manager.ConnectManualAsync(newEndpoint, null, null, default);
        if (devices.Items.Cast<Device>().Any(d => d.Serial == oldEndpoint))
            throw new InvalidOperationException("Profile address change left the old UI entry until a manual refresh");
        await MonitorDevicesAsync(default);
        if (devices.Items.Count != 1 || (devices.SelectedItem as Device)?.Serial != newEndpoint || settings.Profile?.Endpoint != newEndpoint)
            throw new InvalidOperationException("New target address did not replace the old row and saved record");
        if (!fake.Commands.Any(a => a.SequenceEqual(new[] { "disconnect", oldEndpoint })))
            throw new InvalidOperationException("Old offline target was not retired");
        SetAutoReconnect(true); nextHeartbeat = default; RequestDeviceRefresh();
        int identityBefore = fake.Commands.Count(a => a.Contains("ro.serialno"));
        await MonitorDevicesAsync(default);
        if (fake.Commands.Count(a => a.Contains("ro.serialno")) != identityBefore + 1 ||
            nextHeartbeat < DateTimeOffset.UtcNow.AddSeconds(55))
            throw new InvalidOperationException("Background heartbeat was duplicated by inventory refresh or not throttled to 60 seconds");
        RequestDeviceRefresh(); await MonitorDevicesAsync(default);
        if (fake.Commands.Count(a => a.Contains("ro.serialno")) != identityBefore + 1)
            throw new InvalidOperationException("An inventory refresh forced an extra phone wakeup");
        fake.FailInventory = true; RequestDeviceRefresh(); await MonitorDevicesAsync(default);
        int failedCommands = fake.Commands.Count;
        await MonitorDevicesAsync(default);
        if (fake.Commands.Count != failedCommands || nextDeviceRefresh < DateTimeOffset.UtcNow.AddSeconds(25))
            throw new InvalidOperationException("ADB failure caused a tight background retry loop");
        nextHeartbeat = default;
        await MonitorDevicesAsync(default);
        if (Manager.NextRetryAt is null || NextConnectionCheck != Manager.NextRetryAt ||
            NextConnectionCheck >= nextHeartbeat || !hint.Text.Contains($"2/{ConnectionManager.MaxRecoveryAttempts}"))
            throw new InvalidOperationException("Background heartbeat masked the retry deadline or countdown");
        int beforeDeadline = fake.Commands.Count;
        nextHeartbeat = default;
        await MonitorDevicesAsync(default);
        if (fake.Commands.Count != beforeDeadline || NextConnectionCheck != Manager.NextRetryAt)
            throw new InvalidOperationException("Heartbeat preempted the retry deadline");
        fake.FailInventory = false;
        fake.Inventory = "192.0.2.88:5555 device model:Old_Phone";
        fake.FailConnect = true;
        await Retry(default);
        fake.FailConnect = false;
        if (!Manager.RetryPaused || !storage.Load().ReconnectPaused || !footer.Text.Contains("暂停"))
            throw new InvalidOperationException("Failed manual retry did not pause and persist");
        CreateManager(adbPath, fake);
        nextHeartbeat = default; RequestDeviceRefresh();
        int beforePaused = fake.Commands.Count;
        await MonitorDevicesAsync(default);
        if (!Manager.RetryPaused || fake.Commands.Skip(beforePaused).Any(a => a[0] != "devices"))
            throw new InvalidOperationException("Restart or inventory refresh resumed paused attempts");
        fake.Inventory = newEndpoint + " device model:Test_Phone";
        await Retry(default);
        if (!Connected || Manager.RetryPaused || storage.Load().ReconnectPaused)
            throw new InvalidOperationException("Explicit recovery did not release the persisted pause");
        fake.Commands.Clear();
        fake.Inventory = "PHONE-B device usb:2\nPHONE-A unauthorized usb:1";
        settings.ReconnectPaused = true;
        CreateManager(adbPath, fake);
        RequestDeviceRefresh(interruptMonitor: true); await MonitorDevicesAsync(default);
        if (fake.Commands.Any(a => a.Contains("tcpip") || a[0] == "connect"))
            throw new InvalidOperationException("An unrelated or unauthorized USB phone triggered recovery");
        fake.Inventory = "PHONE-B device usb:2\nPHONE-A device usb:1";
        RequestDeviceRefresh(); await MonitorDevicesAsync(default);
        if (!Connected || Manager.RetryPaused || storage.Load().ReconnectPaused ||
            fake.Commands.Single(a => a.Contains("tcpip"))[1] != "PHONE-A" ||
            fake.Commands.Single(a => a[0] == "connect")[1] != newEndpoint)
            throw new InvalidOperationException("USB authorization did not wake the paused target");
        fake.Inventory += "\n" + newEndpoint + " device";
        nextForegroundCheck = default;
        int previousChecks = fake.Commands.Count(a => a.Contains("ro.serialno"));
        MinimizeToTray(); RestoreWindow();
        await MonitorDevicesAsync(default);
        if (fake.Commands.Count(a => a.Contains("ro.serialno")) <= previousChecks ||
            fake.Commands.Count(a => a[0] == "connect") != 1 || fake.Commands.Count(a => a.Contains("tcpip")) != 1)
            throw new InvalidOperationException("Tray restore skipped verification or restarted a healthy connection");
        fake.Inventory = "PHONE-A device usb:1";
        nextForegroundCheck = default;
        RequestForegroundCheck(); RequestForegroundCheck();
        await MonitorDevicesAsync(default);
        if (fake.Commands.Count(a => a[0] == "connect") != 2 || !Connected)
            throw new InvalidOperationException("Foreground did not reconnect exactly once");
        settings.Profile = null;
        CreateManager(adbPath, fake);
        fake.Commands.Clear(); devices.Items.Clear();
        fake.Inventory = "PHONE-A device usb:1\nPHONE-B device usb:2";
        RequestDeviceRefresh(); await MonitorDevicesAsync(default);
        if (Manager.Current is not null || fake.Commands.Any(a => a.Contains("tcpip")))
            throw new InvalidOperationException("An ambiguous USB list was auto-selected");
        fake.Inventory = "";
        RequestDeviceRefresh(); await MonitorDevicesAsync(default);
        fake.Inventory = "PHONE-A device usb:1";
        RequestDeviceRefresh(interruptMonitor: true); await MonitorDevicesAsync(default);
        if (!Connected || Manager.Current?.Serial != "PHONE-A" || fake.Commands.Count(a => a[0] == "connect") != 1)
            throw new InvalidOperationException("First authorized USB phone was not automatically connected");
        File.WriteAllLines(reportPath, [
            "PASS USB authorization wakes only the saved phone, even after retry exhaustion",
            "PASS tray restore checks healthy connections and foreground requests coalesce",
            "PASS first USB auto-connect requires one unambiguous authorized phone",
            "PASS recovery countdown and deadline override both long and short heartbeat periods",
            "PASS automatic recovery stays paused across restart until explicit retry",
            "PASS settings owns the auto reconnect toggle and saves changes to the existing preference",
            "PASS USB insertion, authorization and removal refresh with auto reconnect disabled",
            "PASS native USB notifications request refresh and interrupt stale background work",
            "PASS foreground operations defer refresh and the next poll resumes it",
            "PASS IP change immediately removes the old UI row and saves the new target",
            "PASS only the old offline target connection is retired",
            "PASS background inventory waits 30 seconds and skips redundant timer ticks",
            "PASS background heartbeat waits 60 seconds and shares identity checks with inventory",
            "PASS unavailable ADB backs off rather than retrying on every timer tick"]);
    }

    internal async Task VerifyApkDrop(string reportPath)
    {
        var fake = new RefreshTestAdb { Inventory = "PHONE-A device usb:1 model:Test_Phone" };
        settings.Profile = null; SetAutoReconnect(false);
        CreateManager(Path.Combine(storage.DirectoryPath, "test-adb.exe"), fake);
        await RefreshDevices(default);
        string path = Path.Combine(storage.DirectoryPath, "拖拽 test & release-" + Guid.NewGuid().ToString("N") + ".apk");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var output = new StreamWriter(zip.CreateEntry("AndroidManifest.xml").Open())) output.Write("test fixture");
        try
        {
            var drop = new DataObject(DataFormats.FileDrop, new[] { path });
            var args = new DragEventArgs(drop, 0, 0, 0, DragDropEffects.Copy, DragDropEffects.None);
            ApkDragEnter(this, args);
            if (!AllowDrop || !card.AllowDrop || !deviceName.AllowDrop || args.Effect != DragDropEffects.Copy)
                throw new InvalidOperationException("APK drop is not accepted over the window and device card");
            busy = true; ApkDragEnter(this, args); busy = false;
            if (args.Effect != DragDropEffects.None) throw new InvalidOperationException("A busy operation accepted another APK drop");
            await InstallDroppedApksAsync(new[] { path });
            if (busy || installing || installFailed || !installNotice.Contains("安装完成") || settings.AutoReconnect)
                throw new InvalidOperationException("APK drop did not finish cleanly or changed reconnect preferences");
            if (!fake.Commands.Any(a => a.SequenceEqual(new[] { "-s", "PHONE-A", "install", "-r", "-t", path })))
                throw new InvalidOperationException("APK drop did not use the selected target and literal path");
            string previousState = lastStatus.State; fake.FailInstall = true;
            await InstallDroppedApksAsync(new[] { path });
            if (busy || installing || !installFailed || lastStatus.State != previousState)
                throw new InvalidOperationException("Install failure changed the connection state or left controls locked");
            fake.Inventory = ""; await RefreshDevices(default); ApkDragEnter(this, args);
            if (args.Effect != DragDropEffects.None || installButton.Enabled)
                throw new InvalidOperationException("Disconnected target still accepted APK installation");
            File.WriteAllLines(reportPath, [
                "PASS APK drop is accepted on the main window and child controls",
                "PASS busy / disconnected device rejects new installation drops",
                "PASS APK installs to the selected USB phone without changing reconnect preferences",
                "PASS install success is reported and the operation is released"]);
        }
        finally { File.Delete(path); }
    }
    internal async Task VerifyMirroring(string reportPath)
    {
        settings.ScrcpyPath = "";
        string bundled = Path.Combine(BundledToolsDirectory, "scrcpy.exe");
        if (ScrcpyPath != bundled || RequireScrcpyFolder(ScrcpyPath) != BundledToolsDirectory ||
            !File.Exists(Path.Combine(BundledToolsDirectory, "adb.exe")))
            throw new InvalidOperationException("Published application cannot use its bundled scrcpy and ADB");
        var fake = new RefreshTestAdb { Inventory = "PHONE-A device usb:1 model:Test_Phone" };
        settings.Profile = null;
        CreateManager(Path.Combine(storage.DirectoryPath, "test-adb.exe"), fake);
        if (mirrorButton.Enabled) throw new InvalidOperationException("Mirror enabled with no target");
        await RefreshDevices(default);
        if (!mirrorButton.Enabled) throw new InvalidOperationException("Authorized USB device cannot be mirrored");

        string directory = Directory.CreateDirectory(Path.Combine(storage.DirectoryPath, "scrcpy 测试目录")).FullName;
        settings.ScrcpyPath = Path.Combine(directory, "scrcpy.exe");
        File.WriteAllText(settings.ScrcpyPath, "test fixture, never executed");
        File.WriteAllText(Path.Combine(directory, "scrcpy-server"), "test fixture");
        var start = MirrorStartInfo(settings.ScrcpyPath, adbPath, "PHONE-A", "小米 · Test Phone");
        if (start.FileName != settings.ScrcpyPath || start.WorkingDirectory != directory || start.Environment["ADB"] != adbPath ||
            start.Environment["SCRCPY_SERVER_PATH"] != Path.Combine(directory, "scrcpy-server") ||
            !start.ArgumentList.Take(2).SequenceEqual(new[] { "--serial", "PHONE-A" }) ||
            start.ArgumentList.Any(argument => argument.StartsWith("--") && argument.Contains("clipboard")) || start.UseShellExecute)
            throw new InvalidOperationException("Mirror launch is not pinned to the selected transport, ADB, and clipboard policy");

        fake.Inventory = "PHONE-A unauthorized usb:1 model:Test_Phone\nPHONE-B device usb:2";
        await StartMirroringAsync();
        if (mirrorProcess is not null || !mirrorFailed || !shortNotice.Text.Contains("镜像"))
            throw new InvalidOperationException("Mirror started or silently switched devices when selected phone became unauthorized");

        var profile = new Profile("PHONE-A", "", "Test phone", "192.0.2.10:5555", "adb-PHONE-A", false);
        settings.Profile = profile;
        CreateManager(adbPath, fake);
        const string alias = "adb-PHONE-A._adb-tls-connect._tcp";
        fake.Inventory = profile.Endpoint + " offline\n" + alias + " device\nPHONE-B device usb:2";
        if (await Manager.VerifyTargetTransportAsync(profile.Endpoint, profile.Serial, default) != alias)
            throw new InvalidOperationException("Verified wireless alias was not selected");
        try
        {
            await Manager.VerifyTargetTransportAsync(alias, "PHONE-B", default);
            throw new InvalidOperationException("Mirror accepted a mismatched device identity");
        }
        catch (IOException) { }
        File.WriteAllLines(reportPath, [
            "PASS default mirror uses the bundled scrcpy and includes its ADB fallback",
            "PASS mirror requires an authorized selected device and does not fall back to another USB device",
            "PASS scrcpy receives literal paths, shared ADB and explicit transport, with its default clipboard behavior",
            "PASS mirror checks the saved wireless identity and can use its authorized mDNS alias"]);
    }

    private sealed class RefreshTestAdb : IAdb, IServiceDiscovery
    {
        internal string Inventory = "";
        internal bool FailInstall;
        internal bool FailConnect;
        internal bool FailInventory;
        internal List<string[]> Commands { get; } = [];
        public Task<CommandResult> RunAsync(IReadOnlyList<string> args, CancellationToken token, int timeoutSeconds = 8, string? input = null)
        {
            token.ThrowIfCancellationRequested(); Commands.Add(args.ToArray());
            if (FailInventory && args[0] == "devices") throw new IOException("test ADB unavailable");
            if (FailConnect && args[0] == "connect") return Task.FromResult(new CommandResult(1, "offline"));
            if (args.Contains("addr")) return Task.FromResult(new CommandResult(0, "3: wlan0 inet 192.0.2.20/24 scope global wlan0"));
            if (args[0] == "disconnect") Inventory = string.Join('\n', Inventory.Split('\n').Where(line => !line.StartsWith(args[1] + " ", StringComparison.Ordinal)));
            return Task.FromResult(new CommandResult(args.Contains("install") && FailInstall ? 1 : 0, args[0] == "devices" ? Inventory : args.Contains("install") ? FailInstall ? "Failure [INSTALL_FAILED_UPDATE_INCOMPATIBLE]" : "Success" : args[^1] switch
            { "ro.serialno" => "PHONE-A", "ro.product.model" => "Test phone", "ro.product.brand" => "xiaomi", "service.adb.tcp.port" => "5555", _ => "" }));
        }
        public Task<IReadOnlyList<MdnsService>> DiscoverAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<MdnsService>>([]);
    }
}
