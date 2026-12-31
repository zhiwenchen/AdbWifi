using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AdbWifi.Core;

public sealed class QrPairingSession
{
    public string ServiceName { get; } = "studio-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
    public string Password { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    public DateTimeOffset ExpiresAt { get; init; } = DateTimeOffset.UtcNow.AddMinutes(3);
    public string Payload => $"WIFI:T:ADB;S:{ServiceName};P:{Password};;";
    public override string ToString() => $"QR pairing {ServiceName} (secret hidden)";
}

public static partial class QrPairing
{
    public static async Task<string> WaitForScanAsync(IAdb adb, QrPairingSession session, Action<string> progress, CancellationToken ct,
        IServiceDiscovery? discovery = null)
    {
        discovery ??= new MdnsDiscovery(_ => { });
        MdnsService? scanned = null;
        progress("等待手机扫码…");
        while (DateTimeOffset.UtcNow < session.ExpiresAt)
        {
            ct.ThrowIfCancellationRequested();
            var services = await discovery.DiscoverAsync(ct);
            scanned = services.FirstOrDefault(s => s.Name == session.ServiceName && s.Kind == "_adb-tls-pairing._tcp");
            if (scanned is not null) break;
            await Task.Delay(1500, ct);
        }
        if (scanned is null) throw new TimeoutException("二维码已过期，请刷新后重新扫描。请确认手机与电脑在同一局域网。");
        progress("已扫码，正在配对…");
        var pair = await adb.RunAsync(["pair", scanned.Endpoint], ct, 20, session.Password);
        pair.EnsureSuccess();
        if (!pair.Output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase)) throw new IOException("手机尚未确认配对成功，请重新扫码。");
        string guid = GuidPattern().Match(pair.Output).Groups[1].Value;
        string host = Host(scanned.Endpoint);
        progress("配对成功，正在连接…");
        for (int n = 0; n < 15; n++)
        {
            ct.ThrowIfCancellationRequested();
            var services = await discovery.DiscoverAsync(ct);
            var found = services.FirstOrDefault(s => s.Kind == "_adb-tls-connect._tcp" && Host(s.Endpoint) == host &&
                (guid.Length == 0 || s.Name == guid || s.Name == "adb-" + guid || s.Name.StartsWith("adb-" + guid + "-", StringComparison.Ordinal)));
            if (found is not null) return found.Endpoint;
            // If ADB already auto-connected, its authenticated GUID transport can report the TLS port.
            if (guid.Length > 0)
            {
                var listed = await adb.RunAsync(["devices", "-l"], ct, 6);
                var transport = Parsing.Devices(listed.Output).FirstOrDefault(d => d.State == "device" &&
                    (d.Serial == guid + "._adb-tls-connect._tcp" || d.Serial == "adb-" + guid + "._adb-tls-connect._tcp"));
                if (transport is not null)
                {
                    var port = await adb.RunAsync(["-s", transport.Serial, "shell", "getprop", "service.adb.tls.port"], ct);
                    if (port.Ok && int.TryParse(port.Output.Trim(), out int number) && number is > 0 and <= 65535)
                        return Parsing.Endpoint($"{host}:{number}");
                }
            }
            await Task.Delay(1000, ct);
        }
        throw new IOException("配对成功，但尚未发现连接端口。可在“直接连接”中填写手机无线调试首页的地址。");
    }

    private static string Host(string endpoint) => endpoint[..endpoint.LastIndexOf(':')];
    [GeneratedRegex(@"guid=([^\]\)\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex GuidPattern();
}
