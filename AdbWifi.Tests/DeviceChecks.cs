using AdbWifi.Core;

internal static class DeviceChecks
{
    private const string Prompt = "login with \"adb shell auth\" to continue.";
    internal static async Task Run(Func<string, Func<Task>, Task> test, Action<bool, string> check)
    {
        var profile = new Profile("PHONE-A", "", "Phone", "192.168.1.10:5555", "", true);
        await test("inventory reuses short-lived identity checks and invalidates offline transports", async () =>
        {
            string listing = profile.Endpoint + " device";
            string identity = "PHONE-A";
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0,
                a[0] == "devices" ? listing : a.Contains("ro.serialno") ? identity : "xiaomi")));
            var manager = new ConnectionManager(backend, _ => { }, profile, backend);
            for (int i = 0; i < 12; i++) await manager.DevicesAsync(default, TimeSpan.FromSeconds(60));
            check(backend.Calls.Count(a => a.Contains("ro.serialno")) == 1, "inventory repeatedly woke the phone for identity");
            await manager.DevicesAsync(default, TimeSpan.FromTicks(1));
            check(backend.Calls.Count(a => a.Contains("ro.serialno")) == 2, "expired identity cache was reused");
            listing = profile.Endpoint + " offline";
            check((await manager.DevicesAsync(default, TimeSpan.FromSeconds(60))).Count == 0, "offline row survived");
            identity = "OTHER"; listing = profile.Endpoint + " device";
            check((await manager.DevicesAsync(default, TimeSpan.FromSeconds(60))).Count == 0, "reappearing IP reused an old identity");
            identity = "PHONE-A"; await manager.DevicesAsync(default);
            identity = "OTHER";
            check((await manager.DevicesAsync(default)).Count == 0, "explicit refresh skipped live identity verification");
        });
        await test("wrong identity pauses recovery immediately even with a previously valid cache", async () =>
        {
            string identity = "PHONE-A";
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(a[0] == "connect" ? 1 : 0,
                a[0] == "devices" ? profile.Endpoint + " device" : a.Contains("ro.serialno") ? identity : "xiaomi")));
            var manager = new ConnectionManager(backend, _ => { }, profile, backend);
            await manager.DevicesAsync(default, TimeSpan.FromSeconds(60)); identity = "OTHER";
            string state = ""; manager.StatusChanged += s => state = s.State;
            await manager.TickAsync(default);
            check(state == "重连已暂停" && manager.RetryPaused, "heartbeat trusted a stale cache");
            int before = backend.Calls.Count;
            await manager.TickAsync(default); await manager.TickAsync(default);
            check(backend.Calls.Count == before, "backoff continued issuing phone commands");
        });
        await test("device picker hides shared network transports without querying their brands", async () =>
        {
            const string other = "192.168.162.123:5555";
            string listing = $"PHONE-A device usb:1 model:Pixel_8\nPHONE-B unauthorized usb:2\n{profile.Endpoint} device model:Pixel_8\n{other} device model:Nexus_4\nemulator-5554 device model:Emulator\n192.168.1.99:5555 offline";
            bool wrongTarget = false;
            var backend = new Fake((a, _, _, _) =>
            {
                if (a[0] == "devices") return Task.FromResult(new CommandResult(0, listing));
                if (a[0] != "-s" || a[1] == other || a[1].StartsWith("emulator-")) throw new IOException("queried unrelated device");
                return Task.FromResult(new CommandResult(0, a.Contains("ro.serialno") ? wrongTarget ? "OTHER" : "PHONE-A" : "google"));
            });
            var manager = new ConnectionManager(backend, _ => { }, profile, backend);
            var visible = await manager.DevicesAsync(default);
            check(visible.Count == 3 && visible.Count(d => d.Usb) == 2 && visible.Single(d => !d.Usb).Serial == profile.Endpoint,
                "shared network / emulator leaked into picker");
            wrongTarget = true;
            visible = await manager.DevicesAsync(default);
            check(visible.All(d => d.Usb), "reused target IP displayed another phone");
            manager = new ConnectionManager(backend, _ => { }, discovery: backend);
            check((await manager.DevicesAsync(default)).All(d => d.Usb), "no-profile picker exposed global network transports");
            check(!backend.Calls.Any(a => a[0] is "connect" or "disconnect"), "refresh modified shared connections");
        });
        await test("device names reject login prompts and preserve legitimate brands", () =>
        {
            foreach (string value in new[] { Prompt, "error: closed", "Permission denied", "xiaomi\nlogin required", "password:" })
                check(DeviceNames.Property(value) == "", "shell response became a device property");
            check(DeviceNames.Format(Prompt, "Nexus 4") == "Nexus 4", "saved prompt survived display formatting");
            check(DeviceNames.Format("Xiaomi", "23116PN5BC") == "小米 · 23116PN5BC", "legitimate brand regressed");
            check(DeviceNames.Property("Redmi Note 14 Pro+ 5G") == "Redmi Note 14 Pro+ 5G", "valid model rejected");
            foreach (string value in new[] { Prompt, "unknown", "PHONE-A\nPHONE-B", "", "permission denied" })
            {
                bool rejected = false;
                try { Parsing.DeviceIdentity(value); } catch (IOException) { rejected = true; }
                check(rejected, "invalid identity accepted");
            }
            check(Parsing.DeviceIdentity("ABC_12-foo.3\n") == "ABC_12-foo.3", "valid serial rejected");
            return Task.CompletedTask;
        });
        await test("successful adb exit with login prompt never establishes a target", async () =>
        {
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a.Contains("ro.serialno") ? Prompt : "")));
            var manager = new ConnectionManager(backend, _ => { }, discovery: backend);
            bool rejected = false;
            try { await manager.ConnectManualAsync(profile.Endpoint, null, null, default); } catch (IOException) { rejected = true; }
            check(rejected && manager.Current is null, "login-only service was remembered as a phone");
        });
        await test("rejected target is cleaned up once and recovery stops without touching other phones", async () =>
        {
            const string other = "192.168.1.21:5555";
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] switch
            {
                "devices" => other + " device model:Nexus_4",
                "-s" => "PHONE-B",
                _ => ""
            })));
            var clock = new TestClock();
            var manager = new ConnectionManager(backend, _ => { }, profile, new Services(profile.Endpoint), timeProvider: clock);
            await manager.TickAsync(default); clock.Advance(TimeSpan.FromSeconds(3)); await manager.TickAsync(default);
            check(manager.RetryPaused && manager.Current == profile, "wrong phone triggered further recovery");
            check(!backend.Calls.Any(a => a.Contains(other)), "another transport was contacted");
            check(backend.Calls.Single(a => a[0] == "disconnect")[1] == profile.Endpoint, "failed connection was not cleaned up");
        });
        foreach (bool failInventory in new[] { false, true })
        {
            await test($"eight attempts respect deadlines and stop, inventory errors={failInventory}", async () =>
            {
                var clock = new TestClock();
                bool available = false;
                var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(
                    !available && (a[0] == "connect" || (failInventory && a[0] == "devices")) ? 1 : 0,
                    a.Contains("ro.serialno") ? profile.Serial : "")));
                var manager = new ConnectionManager(backend, _ => { }, profile, new Services(profile.Endpoint), timeProvider: clock);
                if (!failInventory)
                {
                    await manager.TickAsync(default);
                    check(manager.NextRetryAt == clock.GetUtcNow().AddSeconds(3), "first missed heartbeat was not rechecked promptly");
                    clock.Advance(TimeSpan.FromSeconds(3));
                }
                for (int i = 1; i <= 8; i++)
                {
                    await manager.TickAsync(default);
                    check(manager.FailedRecoveryAttempts == i, "missed the scheduled recovery");
                    if (i == 8) break;
                    var wait = manager.NextRetryAt!.Value - clock.GetUtcNow();
                    double nominal = 5 << (i - 1);
                    check(wait.TotalSeconds >= nominal * .9 && wait.TotalSeconds <= Math.Min(300, nominal * 1.1), "unexpected delay");
                    int before = backend.Calls.Count;
                    clock.Advance(wait - TimeSpan.FromTicks(1));
                    await manager.TickAsync(default);
                    check(backend.Calls.Count == before, "premature attempt during backoff");
                    clock.Advance(TimeSpan.FromTicks(1));
                }
                check(manager.RetryPaused && manager.NextRetryAt is null, "failed recovery never paused");
                check(backend.Calls.Count(a => a[0] == (failInventory ? "devices" : "connect")) == 8, "unexpected retry count");
                int stopped = backend.Calls.Count;
                clock.Advance(TimeSpan.FromDays(1));
                await manager.TickAsync(default);
                check(backend.Calls.Count == stopped, "paused recovery still issues commands");
                available = true;
                await manager.RetryNowAsync(default);
                check(!manager.RetryPaused && backend.Calls.Skip(stopped).Count(a => a[0] == "connect") == 1, "explicit retry failed");
            });
        }
        await test("manual retry bypasses backoff and a verified return resets the next outage", async () =>
        {
            var clock = new TestClock();
            bool online = false;
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(
                a[0] == "connect" && !online ? 1 : 0, a[0] == "devices" ? (online ? profile.Endpoint + " device" : "") : profile.Serial)));
            var manager = new ConnectionManager(backend, _ => { }, profile, new Services(profile.Endpoint), timeProvider: clock);
            for (int i = 0; i < 2; i++)
            {
                await manager.TickAsync(default);
                clock.Advance(TimeSpan.FromSeconds(3));
                await manager.TickAsync(default);
                check(manager.FailedRecoveryAttempts == 1 && manager.NextRetryAt is not null, "outage did not start at first retry");
                online = true;
                if (i == 0) await manager.RetryNowAsync(default);
                else await manager.DevicesAsync(default);
                check(manager.FailedRecoveryAttempts == 0 && manager.NextRetryAt is null && !manager.RetryPaused, "verified return did not reset backoff");
                online = false;
            }
        });
        await test("foreground wakes a paused target once without restarting the retry loop", async () =>
        {
            bool available = false;
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(
                a[0] == "connect" && !available ? 1 : 0, a.Contains("ro.serialno") ? profile.Serial : "")));
            var manager = new ConnectionManager(backend, _ => { }, profile, new Services(profile.Endpoint), retryPaused: true);
            await manager.CheckOnActivityAsync(false, default);
            int commands = backend.Calls.Count;
            await manager.TickAsync(default);
            check(manager.RetryPaused && manager.NextRetryAt is null && backend.Calls.Count == commands &&
                backend.Calls.Count(a => a[0] == "connect") == 1, "paused event started a new retry loop");
            available = true;
            await manager.CheckOnActivityAsync(false, default);
            check(!manager.RetryPaused && manager.FailedRecoveryAttempts == 0, "verified event recovery stayed paused");
        });
        await test("activity honors disabled auto reconnect and never tries a stale IP without identity", async () =>
        {
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0,
                a[0] == "devices" ? "OTHER device usb:2\n192.168.1.99:5555 device" : "")));
            var manager = new ConnectionManager(backend, _ => { }, profile, backend) { Enabled = false };
            await manager.CheckOnActivityAsync(true, default);
            await manager.CheckOnActivityAsync(false, default);
            check(backend.Calls.Count == 0, "disabled activity ran commands");
            manager.Enabled = true;
            await manager.CheckOnActivityAsync(false, default);
            check(manager.FailedRecoveryAttempts == 1 && backend.Calls.All(a => a[0] == "devices"), "probed another phone");
        });
        await test("activity bypasses the timer while preserving the retry budget", async () =>
        {
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(a[0] == "connect" ? 1 : 0, "")));
            var manager = new ConnectionManager(backend, _ => { }, profile, new Services(profile.Endpoint), timeProvider: new TestClock());
            await manager.CheckOnActivityAsync(false, default);
            await manager.TickAsync(default);
            await manager.CheckOnActivityAsync(false, default);
            check(manager.FailedRecoveryAttempts == 2 && backend.Calls.Count(a => a[0] == "connect") == 2,
                "activity lost the retry budget or did not bypass the delay");
        });
        await test("cancelling identity verification cleans up only the new candidate", async () =>
        {
            const string candidate = "192.168.1.20:5555";
            using var cancel = new CancellationTokenSource();
            var backend = new Fake((a, token, _, _) =>
            {
                if (a[0] == "-s" && a[1] == candidate) { cancel.Cancel(); return Task.FromCanceled<CommandResult>(token); }
                return Task.FromResult(new CommandResult(a[0] == "connect" && a[1] == profile.Endpoint ? 1 : 0, ""));
            });
            var manager = new ConnectionManager(backend, _ => { }, profile, new Services(candidate));
            try { await manager.RetryNowAsync(cancel.Token); } catch (OperationCanceledException) { }
            check(backend.Calls.Any(a => a.SequenceEqual(new[] { "disconnect", candidate })), "cancelled probe left a new connection behind");
        });
    }
    internal static async Task RunAddressRefresh(Func<string, Func<Task>, Task> test, Action<bool, string> check)
    {
        var profile = new Profile("PHONE-A", "", "Phone", "192.168.1.10:5555", "", true);
        const string next = "192.168.1.99:5555";
        foreach (string oldState in new[] { "offline", "device" })
        {
            await test("IP change replaces the target and retires only an offline old transport (" + oldState + ")", async () =>
            {
                var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] == "devices"
                    ? $"{profile.Endpoint} {oldState}\n{next} device\n192.168.1.88:5555 offline"
                    : a[0] == "-s" ? a[1] == next ? "PHONE-A" : "OTHER-PHONE" : "")));
                var manager = new ConnectionManager(backend, _ => { }, profile, new Services(next));
                await manager.ConnectManualAsync(next, null, null, default);
                check(manager.Current?.Endpoint == next, "new verified address was not adopted");
                var visible = await manager.DevicesAsync(default);
                check(visible.Count == 1 && visible[0].Serial == next, "old address remained in the current device list");
                check(backend.Calls.Any(a => a.SequenceEqual(new[] { "disconnect", profile.Endpoint })) == (oldState == "offline"), "old online device was disconnected or offline address was not retired");
                check(!backend.Calls.Any(a => a[0] == "disconnect" && a[1] == "192.168.1.88:5555"), "another offline device was disconnected");
            });
        }
        await test("offline saved endpoint is hidden and duplicate target aliases collapse", async () =>
        {
            string listing = profile.Endpoint + " offline";
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] == "devices" ? listing : a.Contains("ro.serialno") ? "PHONE-A" : "xiaomi")));
            var manager = new ConnectionManager(backend, _ => { }, profile with { ServiceName = "adb-PHONE-A" }, backend);
            check((await manager.DevicesAsync(default)).Count == 0, "offline saved endpoint was offered as a selectable device");
            listing = profile.Endpoint + " device\nadb-PHONE-A._adb-tls-connect._tcp device";
            var visible = await manager.DevicesAsync(default);
            check(visible.Count == 1 && visible[0].Serial == profile.Endpoint, "same phone had duplicate wireless rows");
        });
    }
    private sealed class Services(string endpoint) : IServiceDiscovery
    {
        public Task<IReadOnlyList<MdnsService>> DiscoverAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<MdnsService>>([new("adb-PHONE-A", "_adb._tcp", endpoint)]);
    }

}

internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan elapsed) => now += elapsed;
}
