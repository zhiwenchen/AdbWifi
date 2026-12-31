using AdbWifi.Core;

const string pngFixture = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jqioAAAAASUVORK5CYII=";
if (args is ["-s", "SCREEN-TEST", "exec-out", "screencap", "-p"])
{
    await Console.OpenStandardOutput().WriteAsync(Convert.FromBase64String(pngFixture));
    return;
}

if (args.Length is 2 or 3 && args[0] == "--live-device-list")
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var saved = new Storage(args.Length == 3 ? args[2] : null).Load().Profile;
    var manager = new ConnectionManager(new AdbProcess(args[1], _ => { }), Console.WriteLine, saved);
    var visible = await manager.DevicesAsync(deadline.Token);
    foreach (var device in visible) Console.WriteLine(device);
    if (visible.Any(d => !d.Usb && (saved is null || (d.Serial != saved.Endpoint && d.Serial != saved.ServiceName + "._adb-tls-connect._tcp"))))
        throw new IOException("Unrelated network device visible");
    Console.WriteLine($"LIVE PASS {visible.Count} visible transport(s); no connections changed");
    return;
}

if (args.Contains("--hang")) { Console.WriteLine("started"); await Task.Delay(60000); return; }
if (args.Contains("--echo-secret")) { Console.WriteLine(await Console.In.ReadLineAsync()); return; }
if (args.Contains("--check-udp")) { await DiscoveryChecks.CheckUdp(); return; }
if (args.Contains("--discover"))
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
    var discovery = new MdnsDiscovery(Console.WriteLine);
    var services = await discovery.DiscoverAsync(deadline.Token);
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(services));
    return;
}
if (args.Length is 2 or 3 && args[0] == "--find-fixed")
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(7));
    var found = await new FixedPortDiscovery(Console.WriteLine).FindAsync(int.Parse(args[1]), deadline.Token, args.Length == 3 ? args[2] : null);
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(found));
    return;
}
if (args.Length == 2 && args[0] == "--live-recovery")
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var storage = new Storage(); var settings = storage.Load();
    var saved = settings.Profile ?? throw new InvalidOperationException("No saved phone to verify");
    var manager = new ConnectionManager(new AdbProcess(args[1], Console.WriteLine), Console.WriteLine, saved);
    string state = ""; manager.StatusChanged += s => { state = s.State; Console.WriteLine($"[{s.State}] {s.Detail}"); };
    await manager.RetryNowAsync(deadline.Token);
    await manager.TickAsync(deadline.Token);
    if (state != "无线已连接" || manager.Current?.Serial != saved.Serial) throw new IOException("Saved phone recovery was not verified");
    settings.Profile = manager.Current; storage.Save(settings);
    Console.WriteLine("LIVE PASS verified current endpoint: " + manager.Current.Endpoint);
    return;
}
if (args.Length == 2 && args[0] == "--decode-qr")
{
    using var input = new BinaryReader(File.OpenRead(args[1] + ".rgb"));
    int width = input.ReadInt32(), height = input.ReadInt32();
    var pixels = input.ReadBytes(width * height * 3);
    var reader = new ZXing.BarcodeReaderGeneric();
    var result = reader.Decode(pixels, width, height, ZXing.RGBLuminanceSource.BitmapFormat.RGB24);
    if (result?.Text != File.ReadAllText(args[1] + ".payload")) throw new Exception("QR pixels do not decode to the generated ADB pairing payload");
    Console.WriteLine("PASS rendered QR image independently decoded to the exact ADB pairing payload");
    return;
}
if (args.Length == 3 && args[0] == "--live-usb")
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    var liveAdb = new AdbProcess(args[1], Console.WriteLine);
    var live = new ConnectionManager(liveAdb, Console.WriteLine);
    string liveState = "";
    live.StatusChanged += s => { liveState = s.State; Console.WriteLine($"[{s.State}] {s.Detail}"); };
    var usb = (await live.DevicesAsync(deadline.Token)).Single(d => d.Serial == args[2] && d.Usb && d.State == "device");
    await live.BootstrapAsync(usb, 5555, deadline.Token);
    await live.TickAsync(deadline.Token);
    if (liveState != "无线已连接") throw new Exception("Initial heartbeat failed");
    Console.WriteLine("LIVE PASS USB -> Wi-Fi + shell identity");
    await live.PauseAsync(true, deadline.Token);
    await live.RetryNowAsync(deadline.Token);
    if (liveState != "无线已连接") throw new Exception("Recovery failed");
    Console.WriteLine("LIVE PASS targeted disconnect -> reconnect");
    for (int i = 0; i < 3; i++)
    {
        await Task.Delay(5000, deadline.Token); await live.TickAsync(deadline.Token);
        if (liveState != "无线已连接") throw new Exception("Heartbeat failed");
    }
    // Set the verified target for the desktop app, without storing pairing secrets.
    var liveStore = new Storage();
    liveStore.Save(new Settings { AdbPath = args[1], Profile = live.Current, AutoReconnect = true });
    Console.WriteLine("LIVE PASS three further heartbeats; verified profile saved");
    return;
}

int passed = 0, failed = 0;
var baseline = new Profile("PHONE-A", "GUID-A", "Test phone", "192.168.1.10:5555", "", true, "test");
async Task Test(string name, Func<Task> test)
{
    try { await test(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e); }
}
void Check(bool value, string reason = "assertion failed") { if (!value) throw new Exception(reason); }
Task Sync(Action action) { action(); return Task.CompletedTask; }
async Task Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

await Test("endpoint validation / IPv6 / shell injection", () => Sync(() =>
{
    Check(Parsing.Endpoint("192.168.1.2:5555") == "192.168.1.2:5555");
    Check(Parsing.Endpoint("[fe80::1%12]:33333") == "[fe80::1%12]:33333");
    foreach (string input in new[] { "127.0.0.1:5555", "0.0.0.0:5555", "1.1.1.1:0", "1.1.1.1:65536", "host:5555", "--help", "1.1.1.1:5555 & echo secret" })
    {
        bool rejected = false; try { Parsing.Endpoint(input); } catch (ArgumentException) { rejected = true; }
        Check(rejected, input + " should be rejected");
    }
}));
await Test("USB / emulator / network / unauthorized classification", () => Sync(() =>
{
    var list = Parsing.Devices("List of devices attached\r\nPHONE-A device usb:1-2 model:Pixel_8\r\nPHONE-B unauthorized\n192.168.1.10:5555 offline\nadb-GUID-A._adb-tls-connect._tcp device model:Test\nemulator-5554 device\n* daemon started successfully *");
    Check(list.Count == 5 && list[0].Usb && list[0].Model == "Pixel 8" && list[1].Usb && !list[2].Usb && !list[3].Usb && !list[4].Usb);
}));
await Test("Wi-Fi address selection avoids VPN / cellular", () => Sync(() =>
{
    Check(Parsing.WifiIp("3: rmnet_data0 inet 10.1.1.1/24\n4: tun0 inet 10.0.0.1/24\n5: wlan0 inet 192.168.1.10/24 brd 192.168.1.255 scope global wlan0") == "192.168.1.10");
    bool rejected = false; try { Parsing.WifiIp("3: rmnet_data0 inet 10.1.1.1/24"); } catch (IOException) { rejected = true; }
    Check(rejected);
}));
await Test("mDNS matches exact identity and ignores pairing services", () => Sync(() =>
{
    var services = Parsing.Services("List of discovered mdns services\nadb-PHONE-A-random _adb-tls-connect._tcp 192.168.1.20:43210\nadb-PHONE-AB-random _adb-tls-connect._tcp 192.168.1.21:43210\nadb-GUID-A _adb-tls-pairing._tcp 192.168.1.20:33333\ninvalid _adb._tcp bad");
    Check(services.Count == 3 && Parsing.Matches(services[0], baseline) && !Parsing.Matches(services[1], baseline) && !Parsing.Matches(services[2], baseline));
}));
await Test("healthy heartbeat requires actual shell and avoids reconnect", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] == "devices" ? "192.168.1.10:5555 device" : "PHONE-A")));
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake);
    string state = ""; manager.StatusChanged += s => state = s.State;
    await manager.TickAsync(default);
    Check(state == "无线已连接" && fake.Calls.Any(a => a.Contains("shell")) && !fake.Calls.Any(a => a[0] == "connect"));
});
await Test("connect success text is insufficient without working shell", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(a.Contains("shell") ? 1 : 0, "connected to 192.168.1.10:5555")));
    var manager = new ConnectionManager(fake, _ => { }, discovery: fake);
    await Throws<IOException>(() => manager.ConnectManualAsync(baseline.Endpoint, null, null, default));
    Check(manager.Current is null);
});
await Test("changed IP / TLS port is rediscovered and identity verified", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult<CommandResult>(a[0] switch
    {
        "devices" => new(0, ""),
        "mdns" => new(0, "adb-PHONE-A-new _adb-tls-connect._tcp 192.168.1.20:43210"),
        "connect" => new(a[1] == baseline.Endpoint ? 1 : 0, ""),
        "-s" => new(0, "PHONE-A"),
        _ => new(1, "unexpected")
    }));
    var clock = new TestClock();
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake, timeProvider: clock);
    await manager.TickAsync(default); Check(!fake.Calls.Any(a => a[0] == "connect"));
    clock.Advance(TimeSpan.FromSeconds(3));
    await manager.TickAsync(default);
    Check(manager.Current?.Endpoint == "192.168.1.20:43210" && !manager.Current.Legacy);
    Check(!fake.Calls.Any(a => a[0] == "kill-server" || (a[0] == "disconnect" && a.Length == 1)));
});
await Test("wrong phone already present on saved IP is never adopted or disconnected", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] == "devices" ? baseline.Endpoint + " device" : a[0] == "-s" ? "PHONE-B" : "")));
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake);
    string state = ""; manager.StatusChanged += s => state = s.State;
    await manager.TickAsync(default); await manager.TickAsync(default);
    Check(state == "重连已暂停" && manager.RetryPaused && manager.Current?.Serial == "PHONE-A");
    Check(!fake.Calls.Any(a => a[0] is "connect" or "disconnect"));
});
await Test("offline cleanup is scoped to target endpoint", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] == "devices" ? "192.168.1.10:5555 offline\n192.168.1.99:5555 offline" : a[0] == "-s" ? "PHONE-A" : "")));
    var clock = new TestClock();
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake, timeProvider: clock);
    await manager.TickAsync(default); clock.Advance(TimeSpan.FromSeconds(3)); await manager.TickAsync(default);
    Check(!fake.Calls.Any(a => a[0] is "connect" or "disconnect"));
    await manager.RetryNowAsync(default);
    Check(fake.Calls.Count(a => a[0] == "disconnect") == 1 && fake.Calls.Single(a => a[0] == "disconnect")[1] == baseline.Endpoint);
});
await Test("concurrent monitor ticks cannot overlap ADB commands", async () =>
{
    int active = 0, maximum = 0;
    var fake = new Fake(async (a, ct, _, _) => { active++; maximum = Math.Max(maximum, active); await Task.Delay(40, ct); active--; return new(0, a[0] == "devices" ? "192.168.1.10:5555 device" : "PHONE-A"); });
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake);
    await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => manager.TickAsync(default)));
    Check(maximum == 1 && fake.Calls.Count == 2);
});
await Test("pause disables monitor without disconnecting", async () =>
{
    var fake = new Fake((_, _, _, _) => Task.FromResult(new CommandResult(0, "")));
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake);
    await manager.PauseAsync(false, default); await manager.TickAsync(default);
    Check(!manager.Enabled && fake.Calls.Count == 0);
});
await Test("USB bootstrap verifies wireless identity before reporting success", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0,
        a.Contains("ro.serialno") ? "PHONE-A" : a.Contains("addr") ? "5: wlan0 inet 192.168.1.10/24 scope global wlan0" : a.Contains("persist.adb.wifi.guid") ? "GUID-A" : "")));
    var manager = new ConnectionManager(fake, _ => { }, discovery: fake);
    string state = ""; manager.StatusChanged += s => state = s.State;
    await manager.BootstrapAsync(new("USB-TRANSPORT", "device", "Test phone", true), 5555, default);
    Check(manager.Current?.Serial == "PHONE-A" && state == "无线已连接");
    int tcp = fake.Calls.FindIndex(a => a.Contains("tcpip"));
    Check(tcp >= 0 && fake.Calls.Skip(tcp + 1).Any(a => a.Contains("192.168.1.10:5555") && a.Contains("ro.serialno")));
});
await Test("no Wi-Fi fails before enabling TCP; unauthorized USB rejected", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a.Contains("ro.serialno") ? "PHONE-A" : "3: rmnet0 inet 10.0.0.1/24")));
    var manager = new ConnectionManager(fake, _ => { }, discovery: fake);
    await Throws<IOException>(() => manager.BootstrapAsync(new("PHONE-A", "device", "Test phone", true), 5555, default));
    await Throws<IOException>(() => manager.BootstrapAsync(new("PHONE-A", "unauthorized", "Test phone", true), 5555, default));
    Check(!fake.Calls.Any(a => a.Contains("tcpip")));
});
await Test("USB recovery skips other phones and follows changed Wi-Fi IP", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0,
        a[0] == "devices" ? "USB-B device usb:2\nPHONE-A device usb:1" : a.Contains("ro.serialno") ? (a[1] == "USB-B" ? "PHONE-B" : "PHONE-A") : a.Contains("addr") ? "5: wlan0 inet 192.168.1.30/24 scope global wlan0" : "")));
    var clock = new TestClock();
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake, timeProvider: clock);
    await manager.TickAsync(default); clock.Advance(TimeSpan.FromSeconds(3)); await manager.TickAsync(default);
    Check(manager.Current?.Endpoint == "192.168.1.30:5555");
    Check(!fake.Calls.Any(a => a.Contains("USB-B") || a.Contains(baseline.Endpoint)));
    Check(fake.Calls.Single(a => a.Contains("tcpip"))[1] == "PHONE-A");
});
await Test("pairing code is stdin only; pairing and connect ports differ", async () =>
{
    string? secret = null;
    var fake = new Fake((a, _, _, input) => { if (a[0] == "pair") secret = input; return Task.FromResult(new CommandResult(0, a[0] == "pair" ? "Successfully paired" : a.Contains("ro.serialno") ? "PHONE-A" : "")); });
    var manager = new ConnectionManager(fake, _ => { }, discovery: fake);
    await manager.ConnectManualAsync("192.168.1.10:44444", "192.168.1.10:33333", "123456", default);
    Check(secret == "123456" && !fake.Calls.SelectMany(a => a).Any(a => a.Contains("123456")));
    await Throws<ArgumentException>(() => manager.ConnectManualAsync("192.168.1.10:33333", "192.168.1.10:33333", "123456", default));
});
await Test("retry backoff stays bounded under long outages", () => Sync(() =>
{
    foreach (int n in new[] { int.MinValue, 0, 1, 2, 3, 4, 5, 6, 7, 100, int.MaxValue })
    {
        double nominal = 5 * Math.Pow(2, Math.Clamp(n, 1, 7) - 1);
        double seconds = ConnectionManager.RetryDelay(n).TotalSeconds;
        Check(seconds >= nominal * .9 && seconds <= Math.Min(300, nominal * 1.1));
    }
}));
await Test("corrupt config recovers; config saves atomically", () => Sync(() =>
{
    string temp = Path.Combine(AppContext.BaseDirectory, "test-data", "AdbWifi-test-" + Guid.NewGuid());
    try
    {
        var store = new Storage(temp); File.WriteAllText(Path.Combine(temp, "settings.json"), "{broken");
        Check(store.Load().Profile is null);
        store.Save(new Settings { Profile = baseline }); Check(store.Load().Profile == baseline);
        Check(!File.Exists(Path.Combine(temp, "settings.json.tmp")));
    }
    finally { Directory.Delete(temp, true); }
}));
await Test("real hung child is bounded by timeout", async () =>
{
    var adb = new AdbProcess(Environment.ProcessPath!, _ => { });
    var watch = System.Diagnostics.Stopwatch.StartNew();
    await Throws<TimeoutException>(() => adb.RunAsync(["--hang"], default, 1));
    Check(watch.Elapsed.TotalSeconds < 8, "hung client did not stop promptly");
});
await Test("real client cancellation propagates", async () =>
{
    var adb = new AdbProcess(Environment.ProcessPath!, _ => { });
    using var ct = new CancellationTokenSource(300);
    await Throws<OperationCanceledException>(() => adb.RunAsync(["--hang"], ct.Token, 10));
});
await Test("screen capture preserves PNG bytes from the ADB subprocess", async () =>
{
    var adb = new AdbProcess(Environment.ProcessPath!, _ => { });
    using var output = new MemoryStream();
    await adb.CapturePngAsync("SCREEN-TEST", output, default);
    Check(output.ToArray().SequenceEqual(Convert.FromBase64String(pngFixture)));
});
await Test("secrets are redacted from child response and logs", async () =>
{
    var messages = new List<string>(); var adb = new AdbProcess(Environment.ProcessPath!, messages.Add);
    var result = await adb.RunAsync(["--echo-secret"], default, 5, "123456");
    Check(result.Ok && !result.Output.Contains("123456") && messages.All(m => !m.Contains("123456")));
});
await Test("brand names and legacy saved profiles", () => Sync(() =>
{
    Check(DeviceNames.Format("xiaomi", "23116PN5BC") == "小米 · 23116PN5BC");
    Check(DeviceNames.Format("samsung", "Galaxy S23") == "三星 · Galaxy S23");
    Check(DeviceNames.Format("", "Android") == "Android");
    var profile = System.Text.Json.JsonSerializer.Deserialize<Profile>("{\"Serial\":\"A\",\"Guid\":\"\",\"Model\":\"Old\",\"Endpoint\":\"192.168.1.2:5555\",\"ServiceName\":\"\",\"Legacy\":true}")!;
    Check(profile.Brand == "" && profile.DisplayName == "Old");
}));
await Test("QR sessions are unique, bounded and use Android payload format", () => Sync(() =>
{
    var a = new QrPairingSession(); var b = new QrPairingSession();
    Check(a.ServiceName.StartsWith("studio-") && a.ServiceName != b.ServiceName && a.Password != b.Password);
    Check(a.Payload == $"WIFI:T:ADB;S:{a.ServiceName};P:{a.Password};;");
    Check(!a.ToString().Contains(a.Password) && a.ExpiresAt > DateTimeOffset.UtcNow);
}));
await Test("QR discovery binds the session and peer, keeps secret out of arguments", async () =>
{
    var session = new QrPairingSession(); int mdnsCalls = 0; string? secret = null;
    var fake = new Fake((a, _, _, input) =>
    {
        if (a[0] == "pair") { secret = input; return Task.FromResult(new CommandResult(0, "Successfully paired to 192.168.1.10:33333 [guid=GUID-QR]")); }
        mdnsCalls++;
        return Task.FromResult(new CommandResult(0, mdnsCalls == 1
            ? $"studio-other _adb-tls-pairing._tcp 192.168.1.11:33333\n{session.ServiceName} _adb-tls-pairing._tcp 192.168.1.10:33333"
            : "adb-other _adb-tls-connect._tcp 192.168.1.10:44445\nadb-GUID-QR _adb-tls-connect._tcp 192.168.1.10:44444\nadb-GUID-QR _adb-tls-connect._tcp 192.168.1.12:44444"));
    });
    string endpoint = await QrPairing.WaitForScanAsync(fake, session, _ => { }, default, fake);
    Check(endpoint == "192.168.1.10:44444" && secret == session.Password);
    Check(fake.Calls.Single(a => a[0] == "pair")[1] == "192.168.1.10:33333");
    Check(fake.Calls.SelectMany(a => a).All(a => !a.Contains(session.Password)));
});
await Test("QR cancellation, expiration and pairing failure are bounded", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(1, "pairing rejected")));
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    await Throws<OperationCanceledException>(() => QrPairing.WaitForScanAsync(fake, new(), _ => { }, cancelled.Token, fake));
    await Throws<TimeoutException>(() => QrPairing.WaitForScanAsync(fake, new() { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) }, _ => { }, default, fake));
    var session = new QrPairingSession();
    var rejected = new Fake((a, _, _, _) => Task.FromResult(a[0] == "mdns"
        ? new CommandResult(0, $"{session.ServiceName} _adb-tls-pairing._tcp 192.168.1.10:33333") : new CommandResult(1, "pairing rejected")));
    await Throws<IOException>(() => QrPairing.WaitForScanAsync(rejected, session, _ => { }, default, rejected));
    Check(!rejected.Calls.Any(a => a[0] == "connect"));
});
await Test("QR workflow reaches verified connection and reads brand", async () =>
{
    var session = new QrPairingSession(); int discovery = 0;
    var fake = new Fake((a, _, _, _) => Task.FromResult<CommandResult>(a[0] switch
    {
        "mdns" => new(0, ++discovery == 1 ? $"{session.ServiceName} _adb-tls-pairing._tcp 192.168.1.10:33333" : "adb-GUID-QR _adb-tls-connect._tcp 192.168.1.10:44444"),
        "pair" => new(0, "Successfully paired [guid=GUID-QR]"),
        "connect" => new(0, "connected"),
        "-s" => new(0, a[^1] switch { "ro.serialno" => "QR-PHONE", "ro.product.model" => "QR Model", "ro.product.brand" => "xiaomi", "persist.adb.wifi.guid" => "GUID-QR", _ => "" }),
        _ => new(1, "unexpected")
    }));
    var manager = new ConnectionManager(fake, _ => { }, discovery: fake);
    using var deadline = new CancellationTokenSource(3000);
    await manager.ConnectQrAsync(session, _ => { }, deadline.Token);
    Check(manager.Current?.Serial == "QR-PHONE" && manager.Current.Endpoint == "192.168.1.10:44444" && manager.Current.DisplayName == "小米 · QR Model");
});
await Test("QR auto-connected GUID transport supplies port if mDNS disappears", async () =>
{
    var session = new QrPairingSession(); int discovery = 0;
    var fake = new Fake((a, _, _, _) => Task.FromResult<CommandResult>(a[0] switch
    {
        "mdns" => new(0, ++discovery == 1 ? $"{session.ServiceName} _adb-tls-pairing._tcp 192.168.1.10:33333" : ""),
        "pair" => new(0, "Successfully paired [guid=adb-GUID-QR]"),
        "devices" => new(0, "adb-GUID-QR._adb-tls-connect._tcp device"),
        "-s" => new(0, "44444"),
        _ => new(1, "unexpected")
    }));
    Check(await QrPairing.WaitForScanAsync(fake, session, _ => { }, default, fake) == "192.168.1.10:44444");
});
await Test("forget clears identity, pauses retries and disconnects only the target", async () =>
{
    var profile = baseline with { ServiceName = "adb-PHONE-A-service" };
    var fake = new Fake((_, _, _, _) => Task.FromResult(new CommandResult(0, "disconnected")));
    var manager = new ConnectionManager(fake, _ => { }, profile, fake);
    bool cleared = false; manager.ProfileChanged += p => cleared = p is null;
    await manager.ForgetAsync(default); await manager.TickAsync(default);
    Check(cleared && manager.Current is null && !manager.Enabled);
    Check(fake.Calls.Count == 2 && fake.Calls.All(a => a.Length == 2 && a[0] == "disconnect"));
    Check(fake.Calls[0][1] == baseline.Endpoint && fake.Calls[1][1] == "adb-PHONE-A-service._adb-tls-connect._tcp");
});
await Test("unreachable old endpoint cannot prevent forgetting and persistence", async () =>
{
    var fake = new Fake((_, _, _, _) => throw new TimeoutException("old endpoint unreachable"));
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake);
    string directory = Path.Combine(AppContext.BaseDirectory, "test-data", "forget-" + Guid.NewGuid());
    try
    {
        var storage = new Storage(directory); var saved = new Settings { Profile = baseline, AutoReconnect = false };
        manager.ProfileChanged += p => { saved.Profile = p; storage.Save(saved); };
        await manager.ForgetAsync(default);
        var reloaded = storage.Load();
        Check(manager.Current is null && reloaded.Profile is null && !reloaded.AutoReconnect);
        await manager.TickAsync(default); Check(fake.Calls.Count == 1);
    }
    finally { Directory.Delete(directory, true); }
});
await Test("forget during cleanup cancellation stays committed", async () =>
{
    using var source = new CancellationTokenSource();
    var fake = new Fake((_, ct, _, _) => { source.Cancel(); return Task.FromCanceled<CommandResult>(ct); });
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake);
    await manager.ForgetAsync(source.Token);
    Check(manager.Current is null && !manager.Enabled);
    var untouched = new ConnectionManager(fake, _ => { }, baseline, fake);
    await Throws<OperationCanceledException>(() => untouched.ForgetAsync(source.Token));
    Check(untouched.Current == baseline);
});
await Test("new IP can be connected immediately after forgetting the old record", async () =>
{
    var fake = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a.Contains("ro.serialno") ? "PHONE-A" : a.Contains("ro.product.brand") ? "xiaomi" : "")));
    var manager = new ConnectionManager(fake, _ => { }, baseline, fake);
    await manager.ForgetAsync(default);
    await manager.ConnectManualAsync("192.168.1.99:5555", null, null, default);
    Check(manager.Enabled && manager.Current?.Endpoint == "192.168.1.99:5555" && manager.Current.Serial == "PHONE-A");
    Check(!fake.Calls.Any(a => a[0] == "connect" && a[1] == baseline.Endpoint));
});
await DiscoveryChecks.Run(Test, Check);
await DeviceChecks.Run(Test, Check);
await DeviceChecks.RunAddressRefresh(Test, Check);
await InstallationChecks.Run(Test, Check);
Console.WriteLine($"\n{passed} passed, {failed} failed");
Environment.ExitCode = failed == 0 ? 0 : 1;

sealed class Fake(Func<string[], CancellationToken, int, string?, Task<CommandResult>> handler) : IAdb, IServiceDiscovery
{
    public List<string[]> Calls { get; } = [];
    public async Task<IReadOnlyList<MdnsService>> DiscoverAsync(CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); return Parsing.Services((await handler(["mdns", "services"], ct, 6, null)).Output); }
    public Task<CommandResult> RunAsync(IReadOnlyList<string> args, CancellationToken token, int timeoutSeconds = 8, string? input = null)
    {
        token.ThrowIfCancellationRequested(); var copy = args.ToArray(); Calls.Add(copy); return handler(copy, token, timeoutSeconds, input);
    }
}
