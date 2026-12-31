using System.Net;
using System.Text.RegularExpressions;

namespace AdbWifi.Core;

public sealed record Device(string Serial, string State, string Model, bool Usb, string Brand = "")
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => DeviceNames.Format(Brand, Model);
    public override string ToString() => $"{DisplayName} · {Serial} [{State}]";
}

public sealed record MdnsService(string Name, string Kind, string Endpoint);
public sealed record Profile(string Serial, string Guid, string Model, string Endpoint, string ServiceName, bool Legacy, string Brand = "")
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => DeviceNames.Format(Brand, Model);
}

public static class DeviceNames
{
    public static string Property(string value)
    {
        value = value.Trim();
        if (value.Length == 0 || value.Length > 100 || value.Any(char.IsControl) ||
            new[] { "login ", "log in ", "error", "permission denied", "unauthorized", "password", "failed", "not found" }
                .Any(prefix => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ||
            value.Contains("adb shell", StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(value, @"^[\p{L}\p{M}\p{N} ._+()&/\-]+$", RegexOptions.CultureInvariant)) return "";
        return value;
    }
    public static string Format(string brand, string model)
    {
        brand = Property(brand); model = Property(model);
        if (model.Length == 0) model = "Android";
        string name = brand.Trim().ToLowerInvariant() switch
        {
            "xiaomi" => "小米", "redmi" => "Redmi", "samsung" => "三星", "google" => "Google",
            "huawei" => "华为", "honor" => "荣耀", "oneplus" => "一加", "oppo" => "OPPO",
            "vivo" => "vivo", "realme" => "realme", "sony" => "索尼", "motorola" => "摩托罗拉",
            "lenovo" => "联想", "asus" => "华硕", "nothing" => "Nothing", _ => brand.Trim()
        };
        return name.Length == 0 || model.StartsWith(name, StringComparison.OrdinalIgnoreCase) ? model : $"{name} · {model}";
    }
}
public sealed record LinkStatus(string State, string Detail, string Endpoint = "", int Failures = 0);
public sealed record CommandResult(int ExitCode, string Output)
{
    public bool Ok => ExitCode == 0;
    public void EnsureSuccess() { if (!Ok) throw new IOException(Output.Trim()); }
}

public interface IAdb
{
    Task<CommandResult> RunAsync(IReadOnlyList<string> args, CancellationToken token, int timeoutSeconds = 8, string? input = null);
}

public static partial class Parsing
{
    public static string DeviceIdentity(string output)
    {
        string serial = output.Trim();
        if (!Regex.IsMatch(serial, @"^[A-Za-z0-9._-]{1,200}$", RegexOptions.CultureInvariant) ||
            new[] { "unknown", "null", "none", "error", "unauthorized", "offline" }.Contains(serial, StringComparer.OrdinalIgnoreCase))
            throw new IOException("设备未返回有效序列号，可能需要额外登录或授权。");
        return serial;
    }
    public static List<Device> Devices(string output) => output.Split('\n')
        .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith("*") && !line.StartsWith("List of"))
        .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .Where(p => p.Length >= 2 && p[1] is "device" or "offline" or "unauthorized" or "recovery" or "sideload")
        .Select(p => new Device(p[0], p[1], p.FirstOrDefault(s => s.StartsWith("model:"))?[6..].Replace('_', ' ') ?? "Android",
            p.Any(s => s.StartsWith("usb:")) || (!p[0].Contains(':') && !p[0].Contains("._tcp") && !p[0].StartsWith("emulator-"))))
        .ToList();

    public static List<MdnsService> Services(string output)
    {
        var result = new List<MdnsService>();
        foreach (var line in output.Split('\n'))
        {
            var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 3 || !p[1].StartsWith("_adb")) continue;
            try { result.Add(new(p[0], p[1].TrimEnd('.'), Endpoint(p[2]))); } catch (ArgumentException) { }
        }
        return result;
    }

    // Restrict user input to an IP literal and port: never pass shell syntax or adb options.
    public static string Endpoint(string text)
    {
        text = text.Trim();
        string host, portText;
        if (text.StartsWith('['))
        {
            int end = text.IndexOf("]:", StringComparison.Ordinal);
            if (end < 0) throw new ArgumentException("IPv6 请使用 [地址]:端口。");
            host = text[1..end]; portText = text[(end + 2)..];
        }
        else
        {
            int split = text.LastIndexOf(':');
            if (split < 1 || text[..split].Contains(':')) throw new ArgumentException("请输入 IP:端口，例如 192.168.1.20:5555。");
            host = text[..split]; portText = text[(split + 1)..];
        }
        if (!IPAddress.TryParse(host, out var ip) || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)
            || !int.TryParse(portText, out int port) || port is < 1 or > 65535)
            throw new ArgumentException("IP 地址或端口无效（端口范围 1–65535）。");
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{ip}]:{port}" : $"{ip}:{port}";
    }

    public static string WifiIp(string output)
    {
        foreach (string line in output.Split('\n'))
        {
            var m = WifiAddress().Match(line);
            if (m.Success && IPAddress.TryParse(m.Groups[1].Value, out var ip) && !IPAddress.IsLoopback(ip)) return ip.ToString();
        }
        throw new IOException("没有读到手机 Wi-Fi IPv4 地址。请先连接 Wi-Fi；VPN/移动数据地址不会被选用。");
    }

    [GeneratedRegex(@"\b(?:wlan\d*|wifi\d*|swlan\d*)(?:@\S+)?\s+inet\s+(\d+\.\d+\.\d+\.\d+)/")]
    private static partial Regex WifiAddress();

    public static bool Matches(MdnsService service, Profile profile)
    {
        if (!service.Kind.StartsWith("_adb-tls-connect") && service.Kind != "_adb._tcp") return false;
        return (!string.IsNullOrEmpty(profile.ServiceName) && service.Name == profile.ServiceName)
            || (!string.IsNullOrEmpty(profile.Serial) && (service.Name == $"adb-{profile.Serial}" || service.Name.StartsWith($"adb-{profile.Serial}-", StringComparison.Ordinal)))
            || (!string.IsNullOrEmpty(profile.Guid) && (service.Name == $"adb-{profile.Guid}" || service.Name.StartsWith($"adb-{profile.Guid}-", StringComparison.Ordinal)));
    }
}
