using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AdbWifi.Core;

public interface IEndpointDiscovery
{
    Task<IReadOnlyList<string>> FindAsync(int port, CancellationToken ct, string? knownEndpoint = null);
}

// Older adbd builds do not advertise _adb._tcp. Probe only the saved fixed
// port on directly attached private LANs, then let ConnectionManager verify
// the device serial over an authorized ADB channel. Never scan other ports.
public sealed class FixedPortDiscovery(Action<string> log) : IEndpointDiscovery
{
    public async Task<IReadOnlyList<string>> FindAsync(int port, CancellationToken ct, string? knownEndpoint = null)
    {
        if (port is < 1024 or > 65535) return [];
        // A phone can be on a routed Wi-Fi segment different from the PC's
        // wired /24. Include its last verified private /24, with the same cap.
        var known = new List<IPAddress>();
        if (knownEndpoint is not null && IPEndPoint.TryParse(knownEndpoint, out var previous))
        {
            var subnet = Candidates(previous.Address, 24).ToArray();
            if (subnet.Length > 0) { known.Add(previous.Address); known.AddRange(subnet); }
        }
        var localCandidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 &&
                !new[] { "virtual", "vmware", "vpn", "tap-", "vethernet" }.Any(s => n.Description.Contains(s, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .SelectMany(a => Candidates(a.Address, a.PrefixLength)))
            .Distinct();
        var candidates = known.Concat(localCandidates).Distinct().Take(508).ToArray();
        var found = new ConcurrentBag<string>();
        int checkedCount = 0;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await Parallel.ForEachAsync(candidates, new ParallelOptions { MaxDegreeOfParallelism = 48, CancellationToken = deadline.Token },
                async (ip, token) =>
                {
                    Interlocked.Increment(ref checkedCount);
                    if (await ProbeAsync(new(ip, port), token).ConfigureAwait(false)) found.Add($"{ip}:{port}");
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        ct.ThrowIfCancellationRequested();
        log($"独立固定端口发现：检查 {checkedCount} 个局域网候选地址，{found.Count} 个返回 ADB 协议响应，接下来验证设备身份。");
        return found.Order(StringComparer.Ordinal).Take(12).ToArray();
    }

    internal static IEnumerable<IPAddress> Candidates(IPAddress local, int prefixLength)
    {
        byte[] bytes = local.GetAddressBytes();
        if (bytes.Length != 4 || prefixLength is < 1 or > 30 ||
            !(bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) || (bytes[0] == 192 && bytes[1] == 168))) yield break;
        uint number = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
        // Larger corporate networks are intentionally not swept: limit to the
        // local /24 and rely on mDNS or an explicit address for other segments.
        int prefix = Math.Max(24, prefixLength);
        uint mask = uint.MaxValue << (32 - prefix), start = number & mask, end = start | ~mask;
        for (uint ip = start + 1; ip < end; ip++)
        {
            if (ip != number) yield return new IPAddress(new byte[] { (byte)(ip >> 24), (byte)(ip >> 16), (byte)(ip >> 8), (byte)ip });
        }
    }

    internal static async Task<bool> ProbeAsync(IPEndPoint endpoint, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(350);
        using var client = new TcpClient(endpoint.AddressFamily);
        try
        {
            await client.ConnectAsync(endpoint.Address, endpoint.Port, timeout.Token).ConfigureAwait(false);
            // A port being open does not establish that it speaks ADB. Send only
            // CNXN and inspect the protocol header; do not send keys or authorize.
            byte[] payload = "host::\0"u8.ToArray(), request = new byte[24 + payload.Length];
            "CNXN"u8.CopyTo(request);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(4), 0x01000001);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8), 1024 * 1024);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(12), (uint)payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(16), (uint)payload.Sum(b => b));
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(20), ~BinaryPrimitives.ReadUInt32LittleEndian(request));
            payload.CopyTo(request, 24);
            var stream = client.GetStream();
            await stream.WriteAsync(request, timeout.Token).ConfigureAwait(false);
            byte[] response = new byte[24];
            await stream.ReadExactlyAsync(response, timeout.Token).ConfigureAwait(false);
            var command = response.AsSpan(0, 4);
            return (command.SequenceEqual("AUTH"u8) || command.SequenceEqual("CNXN"u8) || command.SequenceEqual("STLS"u8)) &&
                BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(20)) == ~BinaryPrimitives.ReadUInt32LittleEndian(response) &&
                BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(12)) <= 16 * 1024 * 1024;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (SocketException) { return false; }
        catch (IOException) { return false; }
    }
}
