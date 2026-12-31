using System.IO.Compression;
using AdbWifi.Core;

internal static class InstallationChecks
{
    internal static async Task Run(Func<string, Func<Task>, Task> test, Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "adbwifi-apk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string first = Path.Combine(directory, "中文 release & special [1].apk"), second = Path.Combine(directory, "second.APK");
            foreach (string path in new[] { first, second })
            { using var zip = ZipFile.Open(path, ZipArchiveMode.Create); using var output = new StreamWriter(zip.CreateEntry("AndroidManifest.xml").Open()); output.Write("test fixture"); }
            var target = new Device("USB-A", "device", "Test phone", true);
            await test("APK installs a batch to the pinned USB target with literal paths", async () =>
            {
                var backend = new Fake((a, _, timeout, _) =>
                {
                    if (a.Contains("install")) check(timeout == 300, "installation used a short heartbeat timeout");
                    return Task.FromResult(new CommandResult(0, a[0] == "devices" ? "USB-A device usb:1 model:Test\nOTHER device usb:2" : a.Contains("install") ? "Performing Streamed Install\nSuccess" : "PHONE-A"));
                });
                var manager = new ConnectionManager(backend, _ => { }, discovery: backend);
                var progress = new List<ApkInstallProgress>();
                await manager.InstallApksAsync(target, null, new[] { first, first, second }, progress.Add, default);
                var installs = backend.Calls.Where(a => a.Contains("install")).ToArray();
                check(installs.Length == 2 && installs[0].SequenceEqual(new[] { "-s", "USB-A", "install", "-r", "-t", first }), "wrong target or shell-expanded filename");
                check(progress.Count == 4 && progress.Count(p => p.Completed) == 2 && progress.All(p => p.Count == 2), "batch progress incorrect");
                check(!backend.Calls.Any(a => a.Contains("uninstall") || a[0] is "connect" or "disconnect"), "install altered connections or removed app data");
            });
            await test("APK validation rejects invalid files before any device command", async () =>
            {
                string invalid = Path.Combine(directory, "invalid.apk"); File.WriteAllText(invalid, "not a zip");
                var backend = new Fake((_, _, _, _) => throw new Exception("invalid file reached adb"));
                var manager = new ConnectionManager(backend, _ => { }, discovery: backend);
                foreach (var paths in new[] { Array.Empty<string>(), new[] { invalid }, new[] { first, Path.Combine(directory, "missing.apk") } })
                {
                    bool rejected = false;
                    try { await manager.InstallApksAsync(target, null, paths, _ => { }, default); } catch (IOException) { rejected = true; }
                    check(rejected, "invalid APK accepted");
                }
                check(backend.Calls.Count == 0, "invalid batch partially installed");
            });
            await test("APK install rejects an offline or identity-mismatched target", async () =>
            {
                foreach (bool offline in new[] { true, false })
                {
                    var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] == "devices" ? offline ? "USB-A offline" : "USB-A device usb:1" : "OTHER-PHONE")));
                    var manager = new ConnectionManager(backend, _ => { }, discovery: backend);
                    bool rejected = false;
                    try { await manager.InstallApksAsync(target, "PHONE-A", new[] { first }, _ => { }, default); } catch (IOException) { rejected = true; }
                    check(rejected && !backend.Calls.Any(a => a.Contains("install")), "offline / wrong device received APK");
                }
            });
            await test("APK batch stops on failure without uninstalling or switching phones", async () =>
            {
                var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(a.Contains("install") ? 1 : 0,
                    a[0] == "devices" ? "USB-A device usb:1" : a.Contains("install") ? "Failure [INSTALL_FAILED_UPDATE_INCOMPATIBLE]" : "PHONE-A")));
                var manager = new ConnectionManager(backend, _ => { }, discovery: backend);
                try { await manager.InstallApksAsync(target, null, new[] { first, second }, _ => { }, default); } catch (IOException) { }
                check(backend.Calls.Count(a => a.Contains("install")) == 1 && !backend.Calls.Any(a => a.Contains("uninstall")), "failed update triggered destructive fallback");
                await manager.DevicesAsync(default); // The connection gate must be released on failure.
            });
            await test("APK install does not treat exit-zero login output as success", async () =>
            {
                var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] == "devices" ? "USB-A device usb:1" :
                    a.Contains("install") ? "login with adb shell auth" : "PHONE-A")));
                var manager = new ConnectionManager(backend, _ => { }, discovery: backend);
                bool rejected = false;
                try { await manager.InstallApksAsync(target, null, new[] { first }, _ => { }, default); } catch (IOException) { rejected = true; }
                check(rejected, "login output reported as install success");
            });
            await test("APK cancellation releases the manager and never starts the next file", async () =>
            {
                using var cancel = new CancellationTokenSource();
                var backend = new Fake((a, token, _, _) =>
                {
                    if (a.Contains("install")) { cancel.Cancel(); return Task.FromCanceled<CommandResult>(token); }
                    return Task.FromResult(new CommandResult(0, a[0] == "devices" ? "USB-A device usb:1" : "PHONE-A"));
                });
                var manager = new ConnectionManager(backend, _ => { }, discovery: backend);
                try { await manager.InstallApksAsync(target, null, new[] { first, second }, _ => { }, cancel.Token); } catch (OperationCanceledException) { }
                check(backend.Calls.Count(a => a.Contains("install")) == 1, "cancellation started another APK");
                await manager.DevicesAsync(default);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
