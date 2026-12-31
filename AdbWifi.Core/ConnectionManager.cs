namespace AdbWifi.Core;

public sealed partial class ConnectionManager(IAdb adb, Action<string> log, Profile? saved = null, IServiceDiscovery? discovery = null,
    IReadOnlyCollection<string>? removedEndpoints = null, TimeProvider? timeProvider = null, bool retryPaused = false)
{
    private readonly IServiceDiscovery discovery = discovery ?? new MdnsDiscovery(log);
    public const int MaxRecoveryAttempts = 8;
    private const int MaxBootstrapAttempts = 3;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim gate = new(1, 1);
    private int failures;
    private int attempt;
    public DateTimeOffset? NextRetryAt { get; private set; }
    public int FailedRecoveryAttempts => attempt;
    private DateTimeOffset nextUsbRecovery;
    private readonly Dictionary<string, string> brandCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Serial, DateTimeOffset At)> identityCache = new(StringComparer.Ordinal);
    private int lastHiddenDeviceCount = -1;
    public Profile? Current { get; private set; } = saved;
    public bool RetryPaused { get; private set; } = retryPaused;
    public bool Enabled
    {
        get;
        set
        {
            if (value && !field) ResetRecovery();
            field = value;
        }
    } = true;
    public event Action<Profile?>? ProfileChanged;
    public event Action<LinkStatus>? StatusChanged;

    private void Status(string state, string detail) => StatusChanged?.Invoke(new(state, detail, Current?.Endpoint ?? "", failures));
    private async Task<string> Shell(string serial, CancellationToken ct, params string[] args)
    {
        var r = await adb.RunAsync(["-s", serial, "shell", .. args], ct);
        r.EnsureSuccess(); return r.Output.Trim();
    }

    private async Task<string> Identity(string serial, CancellationToken ct)
    {
        identityCache.Remove(serial);
        var id = await Shell(serial, ct, "getprop", "ro.serialno");
        if (id.Length == 0) id = await Shell(serial, ct, "getprop", "ro.boot.serialno");
        string identity = Parsing.DeviceIdentity(id);
        identityCache[serial] = (identity, DateTimeOffset.UtcNow);
        return identity;
    }

    private void Remember(Profile profile)
    {
        Current = profile; ResetRecovery();
        ProfileChanged?.Invoke(profile);
    }

    private async Task RememberVerifiedAsync(Profile profile, CancellationToken ct, IReadOnlyList<Device>? inventory = null)
    {
        var previous = Current;
        Remember(profile);
        if (previous is null || previous.Serial != profile.Serial || previous.Endpoint == profile.Endpoint) return;
        log($"目标地址已更新：{previous.Endpoint} → {profile.Endpoint}");
        try
        {
            if (inventory is null)
            {
                var result = await adb.RunAsync(["devices", "-l"], ct, 3);
                result.EnsureSuccess(); inventory = Parsing.Devices(result.Output);
            }
            // An online old IP may now belong to another phone. Retire only an offline saved transport.
            if (inventory.Any(d => d.Serial == previous.Endpoint && d.State == "offline"))
                (await adb.RunAsync(["disconnect", previous.Endpoint], ct, 3)).EnsureSuccess();
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException)
        { log("新地址已验证；旧离线通道暂未清理，下次刷新会隐藏旧地址。"); }
    }

    private async Task<string> ReadBrand(string serial, CancellationToken ct)
    {
        try
        {
            string brand = await Shell(serial, ct, "getprop", "ro.product.brand");
            if (brand.Length == 0) brand = await Shell(serial, ct, "getprop", "ro.product.manufacturer");
            return DeviceNames.Property(brand);
        }
        catch (Exception e) when (e is IOException or TimeoutException) { return ""; }
    }

    public async Task<string> VerifyTargetTransportAsync(string transport, string? expectedSerial, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var result = await adb.RunAsync(["devices", "-l"], ct);
            result.EnsureSuccess();
            var online = Parsing.Devices(result.Output).Where(device => device.State == "device").ToArray();
            var target = online.FirstOrDefault(device => device.Serial == transport);
            if (target is null && Current is { ServiceName.Length: > 0 } profile &&
                profile.Endpoint == transport && profile.Serial == expectedSerial)
                target = online.FirstOrDefault(device => device.Serial == profile.ServiceName + "._adb-tls-connect._tcp");
            if (target is null) throw new IOException("目标设备已离线或尚未授权，请重新连接后再试。");
            string identity = await Identity(target.Serial, ct);
            if (expectedSerial is not null && identity != expectedSerial)
                throw new IOException("目标的设备身份已变化，请重新选择设备。");
            return target.Serial;
        }
        finally { gate.Release(); }
    }

    public async Task<List<Device>> DevicesAsync(CancellationToken ct, TimeSpan? identityMaxAge = null)
    {
        await gate.WaitAsync(ct);
        try
        {
            var r = await adb.RunAsync(["devices", "-l"], ct); r.EnsureSuccess();
            var listed = Parsing.Devices(r.Output);
            foreach (var endpoint in identityCache.Keys.Where(endpoint => !listed.Any(d => d.Serial == endpoint && d.State == "device")).ToArray())
                identityCache.Remove(endpoint);
            var maxAge = TimeSpan.FromSeconds(Math.Clamp(identityMaxAge?.TotalSeconds ?? 0, 0, 60));
            var visible = new List<Device>();
            foreach (var d in listed)
            {
                var target = Current;
                if (!d.Usb)
                {
                    if (d.State != "device") continue;
                    if (target is null || RetryPaused || !ListedTarget(target, d.Serial)) continue;
                    try
                    {
                        bool waiting = Enabled && NextRetryAt is not null;
                        string identity = !waiting && maxAge > TimeSpan.Zero && identityCache.TryGetValue(d.Serial, out var cached) &&
                            DateTimeOffset.UtcNow - cached.At < maxAge ? cached.Serial : await Identity(d.Serial, ct);
                        if (identity != target.Serial)
                        {
                            if (waiting) StopRecovery("当前地址属于另一台手机。");
                            continue;
                        }
                        // A verified transport may have returned without an active connect.
                        if (waiting)
                        {
                            ResetRecovery();
                            Status("无线已连接", "设备已重新上线，已核对手机身份。");
                        }
                    }
                    catch (Exception e) when (e is IOException or TimeoutException) { log("目标通道未通过设备列表身份校验。"); continue; }
                }
                if (d.State != "device") { visible.Add(d); continue; }
                if (!brandCache.TryGetValue(d.Serial, out string? brand))
                {
                    brand = await ReadBrand(d.Serial, ct);
                    if (brand.Length > 0) brandCache[d.Serial] = brand;
                }
                visible.Add(d with { Brand = brand, Model = DeviceNames.Property(d.Model) });
            }
            if (Current is { } current && visible.Any(d => !d.Usb && d.Serial == current.Endpoint))
                visible.RemoveAll(d => !d.Usb && d.Serial != current.Endpoint);
            int hidden = listed.Count - visible.Count;
            if (hidden > 0 && hidden != lastHiddenDeviceCount) log($"设备列表已隐藏 {hidden} 个无关网络或模拟器通道，仅显示 USB 与目标设备。");
            lastHiddenDeviceCount = hidden;
            return visible;
        }
        finally { gate.Release(); }
    }

    public async Task BootstrapAsync(Device device, int port, CancellationToken ct, bool automatic = false)
    {
        if (!device.Usb || device.State != "device") throw new IOException("请先选中一台已授权的 USB 真机；手机上需要允许 USB 调试。");
        if (port is < 1024 or > 65535) throw new ArgumentException("固定端口必须在 1024–65535 之间。");
        await gate.WaitAsync(ct);
        try
        {
            if (automatic && (!Enabled || Current is not null)) return;
            Status("正在开启", "读取手机 Wi-Fi 地址和设备身份…");
            string serial = await Identity(device.Serial, ct);
            string ip = Parsing.WifiIp(await Shell(device.Serial, ct, "ip", "-o", "-4", "addr", "show", "scope", "global"));
            string guid = await Shell(device.Serial, ct, "getprop", "persist.adb.wifi.guid");
            string brand = device.Brand.Length > 0 ? device.Brand : await ReadBrand(device.Serial, ct);
            var profile = new Profile(serial, guid, device.Model, Parsing.Endpoint($"{ip}:{port}"), "", true, brand);
            var inventory = await adb.RunAsync(["devices", "-l"], ct);
            inventory.EnsureSuccess();
            var listed = Parsing.Devices(inventory.Output);
            if (automatic && (!Enabled || Removed(profile.Endpoint) ||
                listed.Count(d => d.Usb) != 1 || !listed.Any(d => d.Usb && d.Serial == device.Serial && d.State == "device")))
            {
                Status("准备连接", "请确认 USB 手机并手动连接。");
                return;
            }
            bool newTransport = !listed.Any(d => d.Serial == profile.Endpoint);
            // Switching adbd can close the USB transport before the command finishes.
            var r = await adb.RunAsync(["-s", device.Serial, "tcpip", port.ToString()], ct, 12);
            if (!r.Ok) log("手机切换 TCP 模式时返回：" + r.Output);
            for (int n = 0; n < MaxBootstrapAttempts; n++)
            {
                await Task.Delay(TimeSpan.FromSeconds(n == 0 ? 1 : 2), ct);
                if (automatic && !Enabled) return;
                if (await Connect(profile.Endpoint, profile, ct, removeIfRejected: newTransport))
                {
                    if (!automatic) Enabled = true;
                    Status("无线已连接", "无线通道已通过设备身份验证。");
                    return;
                }
            }
            Remember(profile);
            if (!automatic) Enabled = true;
            StopRecovery("开启无线调试后连接失败。");
            throw new IOException($"手机已请求开启端口，但 {profile.Endpoint} 尚不可达。已记住设备，自动重连已暂停。请检查同一局域网、路由器客户端隔离、防火墙；暂时保留 USB。");
        }
        finally { gate.Release(); }
    }

    public async Task ConnectManualAsync(string endpoint, string? pairEndpoint, string? code, CancellationToken ct)
    {
        endpoint = Parsing.Endpoint(endpoint);
        if (pairEndpoint is not null)
        {
            pairEndpoint = Parsing.Endpoint(pairEndpoint);
            if (code is null || code.Length != 6 || !code.All(char.IsAsciiDigit)) throw new ArgumentException("配对码需要是手机显示的 6 位数字。");
            if (pairEndpoint == endpoint) throw new ArgumentException("配对端口和连接端口不同：连接端口请查看无线调试首页。");
        }
        await gate.WaitAsync(ct);
        try
        {
            Status("正在连接", pairEndpoint is null ? "连接指定地址并验证身份…" : "正在使用配对码配对…");
            if (pairEndpoint is not null)
            {
                var paired = await adb.RunAsync(["pair", pairEndpoint], ct, 20, code);
                paired.EnsureSuccess();
                if (!paired.Output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase)) throw new IOException("ADB 没有确认配对成功：" + paired.Output);
            }
            Exception? last = null;
            for (int n = 0; n < 3; n++)
            {
                try
                {
                    var r = await adb.RunAsync(["connect", endpoint], ct, 10); r.EnsureSuccess();
                    string serial = await Identity(endpoint, ct);
                    string model = DeviceNames.Property(await Shell(endpoint, ct, "getprop", "ro.product.model"));
                    string guid = await Shell(endpoint, ct, "getprop", "persist.adb.wifi.guid");
                    string service = "";
                    bool legacy = false;
                    try
                    {
                        var services = await discovery.DiscoverAsync(ct);
                        var found = services.FirstOrDefault(s => s.Endpoint == endpoint &&
                            s.Kind is "_adb-tls-connect._tcp" or "_adb._tcp");
                        service = found?.Name ?? ""; legacy = found?.Kind == "_adb._tcp";
                    }
                    catch (Exception e) when (e is IOException or TimeoutException) { log("mDNS 暂不可用：" + e.Message); }
                    if (service.Length == 0 && pairEndpoint is null)
                    {
                        // Directly entered addresses may also be traditional
                        // tcpip ports even when the phone publishes no mDNS.
                        try
                        {
                            string tcpPort = await Shell(endpoint, ct, "getprop", "service.adb.tcp.port");
                            legacy = int.TryParse(tcpPort, out int number) && number > 0 &&
                                endpoint.EndsWith(":" + number, StringComparison.Ordinal);
                        }
                        catch (Exception e) when (e is IOException or TimeoutException) { log("读取端口类型失败：" + e.Message); }
                    }
                    string brand = await ReadBrand(endpoint, ct);
                    await RememberVerifiedAsync(new(serial, guid, model, endpoint, service, legacy, brand), ct); Enabled = true;
                    Status("无线已连接", "已通过实际 shell 命令验证，其他 ADB 工具现在可以使用该设备。");
                    return;
                }
                catch (Exception e) when (e is IOException or TimeoutException) { last = e; }
                await Task.Delay(1000, ct);
            }
            throw new IOException("连接未通过验证。配对端口和连接端口不能混用；请确认无线调试已开启。" + last?.Message, last);
        }
        finally { gate.Release(); }
    }

    private async Task<bool> Connect(string endpoint, Profile expected, CancellationToken ct, string service = "", bool? legacy = null,
        bool removeIfRejected = false)
    {
        bool verified = false;
        try
        {
            var r = await adb.RunAsync(["connect", endpoint], ct, 8);
            if (!r.Ok) return false;
            string id = await Identity(endpoint, ct);
            if (id != expected.Serial)
            {
                StopRecovery("当前地址属于另一台手机。");
                throw new InvalidDataException("当前地址属于另一台手机，已停止连接。");
            }
            verified = true;
            await RememberVerifiedAsync(expected with { Endpoint = endpoint, ServiceName = service.Length == 0 ? expected.ServiceName : service,
                Legacy = legacy ?? expected.Legacy }, ct);
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException) { log("连接未通过校验：" + e.Message); return false; }
        finally
        {
            // Only remove a rejected address absent from the snapshot before this recovery round.
            // Pre-existing shared ADB transports belong to their original callers.
            if (removeIfRejected && !verified)
            {
                try { await adb.RunAsync(["disconnect", endpoint], CancellationToken.None, 2); }
                catch (Exception e) when (e is IOException or TimeoutException) { log("本次未验证通道清理失败，将在设备列表中隐藏。"); }
            }
        }
    }

    private enum CheckTrigger { Timer, Foreground, UsbAttached, Manual }
    public Task TickAsync(CancellationToken ct) => CheckConnectionAsync(CheckTrigger.Timer, ct);
    public Task RetryNowAsync(CancellationToken ct) => CheckConnectionAsync(CheckTrigger.Manual, ct);
    public Task CheckOnActivityAsync(bool usbAttached, CancellationToken ct) =>
        CheckConnectionAsync(usbAttached ? CheckTrigger.UsbAttached : CheckTrigger.Foreground, ct);

    private void ResetRecovery()
    {
        failures = attempt = 0;
        NextRetryAt = null;
        nextUsbRecovery = default;
        RetryPaused = false;
    }

    private void StopRecovery(string reason)
    {
        NextRetryAt = null;
        RetryPaused = true;
        log("自动重连已暂停：" + reason);
        Status("重连已暂停", reason + " 请确认目标手机后手动点击“重新连接”。");
    }

    private void RecoveryFailed(bool manual, bool wasPaused)
    {
        if (wasPaused && RetryPaused)
        {
            Status("重连已暂停", "本次未能恢复连接，后台重试仍已暂停。");
            return;
        }
        if (RetryPaused || !Enabled) return;
        if (manual || ++attempt >= MaxRecoveryAttempts)
        {
            StopRecovery(manual ? "手动重连未成功。" : $"连续 {attempt} 次未能恢复连接。");
            return;
        }
        var delay = RetryDelay(attempt);
        NextRetryAt = clock.GetUtcNow() + delay;
        Status("等待重连", $"已尝试 {attempt}/{MaxRecoveryAttempts} 次，约 {delay.TotalSeconds:0} 秒后重试当前设备。");
    }

    private bool Removed(string address) => removedEndpoints?.Contains(address, StringComparer.OrdinalIgnoreCase) == true;
    private bool ListedTarget(Profile profile, string address) =>
        !Removed(address) && (address == profile.Endpoint ||
            (profile.ServiceName.Length > 0 && address == profile.ServiceName + "._adb-tls-connect._tcp"));

    private async Task CheckConnectionAsync(CheckTrigger trigger, CancellationToken ct)
    {
        bool manual = trigger == CheckTrigger.Manual;
        bool scheduled = trigger == CheckTrigger.Timer;
        if (!scheduled) await gate.WaitAsync(ct);
        else if (!Enabled || RetryPaused || Current is null || !await gate.WaitAsync(0, ct)) return;
        bool wasPaused = RetryPaused;
        try
        {
            if (Current is not { } p) return;
            if (manual) { Enabled = true; ResetRecovery(); }
            if (!Enabled || (scheduled && (RetryPaused || clock.GetUtcNow() < NextRetryAt))) return;
            NextRetryAt = null;
            if (Removed(p.Endpoint) || string.IsNullOrWhiteSpace(p.Serial))
            {
                StopRecovery("目标已删除或没有有效的设备身份。");
                return;
            }
            var devices = await adb.RunAsync(["devices", "-l"], ct, 6);
            devices.EnsureSuccess();
            var listed = Parsing.Devices(devices.Output);
            var network = listed.FirstOrDefault(d => !d.Usb && d.State == "device" && ListedTarget(p, d.Serial));
            if (network is not null)
            {
                try
                {
                    if (await Identity(network.Serial, ct) != p.Serial)
                    {
                        StopRecovery("当前地址属于另一台手机。");
                        return;
                    }
                    if (p.Brand.Length == 0)
                    {
                        string brand = await ReadBrand(network.Serial, ct);
                        if (brand.Length > 0) Remember(p with { Brand = brand });
                    }
                    ResetRecovery();
                    Status("无线已连接", "心跳正常 · 已验证手机响应 · 前台 30 秒 / 后台 60 秒检查");
                    return;
                }
                catch (Exception e) when (e is IOException or TimeoutException) { log("心跳异常：" + e.Message); }
            }
            if (++failures < 2 && scheduled)
            {
                NextRetryAt = clock.GetUtcNow().AddSeconds(3);
                Status("连接检查中", "手机暂未响应，3 秒后再次确认。");
                return;
            }
            Status("正在重连", "正在核对当前设备的地址和身份…");
            if (trigger == CheckTrigger.UsbAttached) nextUsbRecovery = default;
            if (network is null && await Recover(p, listed, manual, ct))
                Status("无线已连接", "连接已恢复，设备身份已验证。");
            else RecoveryFailed(manual, wasPaused);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            failures++;
            log("监控异常：" + e.Message);
            RecoveryFailed(manual, wasPaused);
        }
        finally { gate.Release(); }
    }

    private async Task<bool> Recover(Profile p, List<Device> devices, bool manual, CancellationToken ct)
    {
        // Only use a live address supplied by this phone. An old IP or an open
        // ADB port alone cannot identify the owner after a network change.
        if (!Enabled) return false;
        string? endpoint = null;
        string serviceName = "";
        string? usbPort = null;
        bool? legacy = null;
        var usb = devices.FirstOrDefault(d => d.Usb && d.State == "device" && d.Serial == p.Serial);
        if (p.Legacy && usb is not null)
        {
            if (await Identity(usb.Serial, ct) != p.Serial)
            {
                StopRecovery("USB 设备身份与当前目标不符。");
                return false;
            }
            string ip = Parsing.WifiIp(await Shell(usb.Serial, ct, "ip", "-o", "-4", "addr", "show", "scope", "global"));
            usbPort = p.Endpoint[(p.Endpoint.LastIndexOf(':') + 1)..];
            endpoint = Parsing.Endpoint($"{ip}:{usbPort}");
        }
        else
        {
            try
            {
                var services = await discovery.DiscoverAsync(ct);
                var match = services.FirstOrDefault(s => Parsing.Matches(s, p) && !Removed(s.Endpoint) &&
                    !Removed(s.Name + "._adb-tls-connect._tcp"));
                if (match is not null)
                {
                    endpoint = match.Endpoint;
                    serviceName = match.Name;
                    legacy = match.Kind == "_adb._tcp";
                }
            }
            catch (Exception e) when (e is IOException or TimeoutException) { log("自动发现失败：" + e.Message); }
        }
        // Only an explicit user retry may try an unconfirmed saved address.
        if (manual) endpoint ??= p.Endpoint;
        if (!Enabled || endpoint is null || Removed(endpoint)) return false;
        var existing = devices.FirstOrDefault(d => d.Serial == endpoint);
        if (existing is not null)
        {
            if (existing.State == "device")
            {
                if (await Identity(endpoint, ct) != p.Serial) { StopRecovery("发现的地址属于另一台手机。"); return false; }
                await RememberVerifiedAsync(p with { Endpoint = endpoint, Legacy = legacy ?? p.Legacy,
                    ServiceName = serviceName.Length == 0 ? p.ServiceName : serviceName }, ct, devices);
                return true;
            }
            if (existing.State != "offline" || endpoint != p.Endpoint) return false;
            await adb.RunAsync(["disconnect", endpoint], ct, 5);
        }
        if (Enabled && usb is not null && usbPort is not null && clock.GetUtcNow() >= nextUsbRecovery)
        {
            nextUsbRecovery = clock.GetUtcNow().AddSeconds(45);
            await adb.RunAsync(["-s", usb.Serial, "tcpip", usbPort], ct, 10);
            await Task.Delay(1500, ct);
        }
        if (!Enabled) return false;
        return await Connect(endpoint, p, ct, serviceName, legacy, removeIfRejected: true);
    }

    public static TimeSpan RetryDelay(int attempt)
    {
        // Small jitter avoids synchronized retries after a shared network outage.
        int seconds = 5 << (Math.Clamp(attempt, 1, 7) - 1);
        return TimeSpan.FromSeconds(Math.Min(300, seconds * (0.9 + 0.2 * Random.Shared.NextDouble())));
    }

    public async Task PauseAsync(bool disconnect, CancellationToken ct)
    {
        Enabled = false;
        await gate.WaitAsync(ct);
        try
        {
            if (disconnect && Current is { } p)
            {
                await adb.RunAsync(["disconnect", p.Endpoint], ct, 6);
                if (p.ServiceName.Length > 0) await adb.RunAsync(["disconnect", p.ServiceName + "._adb-tls-connect._tcp"], ct, 6);
            }
            Status("已暂停", disconnect ? "已断开目标通道并停止重连。手机端监听端口仍可能开启。" : "自动重连已暂停，现有无线连接可继续使用。");
        }
        finally { gate.Release(); }
    }

    public async Task ForgetAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Enabled = false;
        await gate.WaitAsync(ct);
        try
        {
            var previous = Current;
            // Commit forgetting before any network cleanup: an unreachable old IP
            // must not prevent deleting a stale record or restore it after restart.
            Current = null; ResetRecovery(); brandCache.Clear(); identityCache.Clear();
            ProfileChanged?.Invoke(null);
            Status("已删除", "连接记录已删除，可以选择设备或扫码重新连接。");
            if (previous is null) return;
            var addresses = new List<string> { previous.Endpoint };
            if (previous.ServiceName.Length > 0) addresses.Add(previous.ServiceName + "._adb-tls-connect._tcp");
            foreach (string address in addresses.Distinct(StringComparer.Ordinal))
            {
                try
                {
                    var result = await adb.RunAsync(["disconnect", address], ct, 5);
                    if (!result.Ok) log("旧地址记录已删除，ADB 通道清理返回：" + result.Output);
                }
                catch (Exception e) when (e is IOException or TimeoutException) { log("旧地址记录已删除，通道清理失败：" + e.Message); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            }
        }
        finally { gate.Release(); }
    }

    public async Task ConnectQrAsync(QrPairingSession session, Action<string> progress, CancellationToken ct)
    {
        string endpoint;
        await gate.WaitAsync(ct);
        try { endpoint = await QrPairing.WaitForScanAsync(adb, session, progress, ct, discovery); }
        finally { gate.Release(); }
        await ConnectManualAsync(endpoint, null, null, ct);
    }
}
