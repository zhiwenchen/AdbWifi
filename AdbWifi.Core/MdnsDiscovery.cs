using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace AdbWifi.Core;

public interface IServiceDiscovery
{
    Task<IReadOnlyList<MdnsService>> DiscoverAsync(CancellationToken ct);
}

// Discovery deliberately does not use adb's mDNS daemon or its cached addresses.
// Each browse opens fresh sockets so Wi-Fi adapter/address changes need no restart.
public sealed class MdnsDiscovery(Action<string> log) : IServiceDiscovery
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly DnsServiceCache cache = new();
    private string network = "";
    public async Task<IReadOnlyList<MdnsService>> DiscoverAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast &&
                    n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
                    .Select(a => a.Address)).Distinct().ToArray();
            string signature = string.Join('|', interfaces.Select(a => a.ToString()).Order());
            if (signature != network) { cache.Clear(); network = signature; }
            if (interfaces.Length == 0) return [];

            using var browse = CancellationTokenSource.CreateLinkedTokenSource(ct);
            browse.CancelAfter(TimeSpan.FromMilliseconds(1400));
            // Legacy QU queries work even when another program owns UDP 5353 exclusively.
            // Keep a shared multicast listener too: Android may send unsolicited updates.
            var readers = new List<Task>();
            var sockets = new List<UdpClient>();
            try
            {
                try
                {
                    var listener = new UdpClient(AddressFamily.InterNetwork);
                    sockets.Add(listener);
                    listener.ExclusiveAddressUse = false;
                    listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    listener.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
                    foreach (var address in interfaces)
                    {
                        try { listener.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"), address); }
                        catch (SocketException) { /* A single unsuitable adapter must not disable other adapters. */ }
                    }
                    readers.Add(Receive(listener, browse.Token));
                }
                catch (SocketException e) { log("共享 mDNS 监听不可用，使用独立单播查询：" + e.SocketErrorCode); }
                foreach (var address in interfaces)
                {
                    try
                    {
                        var client = new UdpClient(new IPEndPoint(address, 0));
                        sockets.Add(client);
                        client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
                        client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                        readers.Add(Receive(client, browse.Token));
                        readers.Add(Query(client, browse.Token));
                    }
                    catch (SocketException e) { log($"网络接口 {address} 的发现暂不可用：{e.SocketErrorCode}"); }
                }
                if (readers.Count > 0) await Task.WhenAll(readers).ConfigureAwait(false);
            }
            finally { browse.Cancel(); foreach (var socket in sockets) socket.Dispose(); }
            ct.ThrowIfCancellationRequested();
            return cache.Snapshot(DateTimeOffset.UtcNow);
        }
        catch (NetworkInformationException e) { log("网络接口正在变化，本轮发现稍后重试：" + e.Message); return []; }
        finally { gate.Release(); }
    }

    private async Task Receive(UdpClient client, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var packet = await client.ReceiveAsync(ct).ConfigureAwait(false);
                if (packet.RemoteEndPoint.Port != 5353) continue;
                cache.Accept(packet.Buffer, DateTimeOffset.UtcNow);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (SocketException e) { log("mDNS 接收结束：" + e.SocketErrorCode); }
    }

    private async Task Query(UdpClient client, CancellationToken ct)
    {
        try
        {
            var target = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
            for (int i = 0; i < 3; i++)
            {
                await client.SendAsync(DnsPacket.Query(cache.Questions(DateTimeOffset.UtcNow)), target, ct).ConfigureAwait(false);
                await Task.Delay(450, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (SocketException) { /* Other active adapters can still complete the browse. */ }
    }
}

internal sealed record DnsRecord(string Name, ushort Type, uint Ttl, bool Flush, string Value, ushort Port = 0);

internal static class DnsPacket
{
    internal static readonly string[] Services = ["_adb._tcp.local", "_adb-tls-connect._tcp.local", "_adb-tls-pairing._tcp.local"];
    internal static byte[] Query(IEnumerable<(string Name, ushort Type)>? followups = null)
    {
        using var data = new MemoryStream();
        data.Write(new byte[12]);
        var questions = Services.Select(s => (Name: s, Type: (ushort)12)).Concat(followups ?? []).Distinct().Take(48).ToArray();
        foreach (var question in questions)
        {
            foreach (string label in question.Name.Split('.'))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(label); data.WriteByte((byte)bytes.Length); data.Write(bytes);
            }
            data.WriteByte(0);
            data.Write([(byte)(question.Type >> 8), (byte)question.Type, 0x80, 1]); // IN + unicast response requested.
        }
        var result = data.ToArray(); result[5] = (byte)questions.Length; return result;
    }

    internal static IReadOnlyList<DnsRecord> Read(byte[] packet)
    {
        if (packet.Length < 12 || (packet[2] & 0x80) == 0 || (packet[3] & 0x0f) != 0) return [];
        var records = new List<DnsRecord>();
        int offset = 12;
        ushort U16(int p) => BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(p, 2));
        try
        {
            int questions = U16(4), count = U16(6) + U16(8) + U16(10);
            if (questions > 64 || count > 512) return [];
            for (int n = 0; n < questions; n++) { Name(packet, ref offset); offset = checked(offset + 4); }
            for (int n = 0; n < count; n++)
            {
                string name = Name(packet, ref offset);
                ushort type = U16(offset), recordClass = U16(offset + 2);
                uint ttl = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(offset + 4, 4));
                int length = U16(offset + 8); offset += 10;
                int end = checked(offset + length);
                if (end > packet.Length) return [];
                if ((recordClass & 0x7fff) == 1)
                {
                    string? value = null; ushort port = 0;
                    int payload = offset;
                    switch (type)
                    {
                        case 12:
                            value = Name(packet, ref payload); if (payload != end) return [];
                            break;
                        case 33 when length >= 7:
                            port = U16(payload + 4); payload += 6;
                            value = Name(packet, ref payload); if (payload != end || port == 0) return [];
                            break;
                        case 1 when length == 4: value = new IPAddress(packet.AsSpan(payload, 4)).ToString(); break;
                        // Global IPv6 records are useful on dual-stack networks. Link-local
                        // IPv6 needs an interface scope and is not guessed from an A record.
                        case 28 when length == 16:
                            var ip = new IPAddress(packet.AsSpan(payload, 16));
                            if (!ip.IsIPv6LinkLocal) value = ip.ToString();
                            break;
                    }
                    if (value is not null) records.Add(new(name, type, ttl, (recordClass & 0x8000) != 0, value, port));
                }
                offset = end;
            }
            return records;
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or IndexOutOfRangeException or InvalidDataException) { return []; }
    }

    private static string Name(byte[] packet, ref int offset)
    {
        int position = offset, jumped = -1, expanded = 0;
        var labels = new List<string>();
        var visited = new HashSet<int>();
        while (true)
        {
            if (position >= packet.Length || !visited.Add(position)) throw new InvalidDataException("Invalid DNS name pointer");
            byte length = packet[position++];
            if (length == 0) { offset = jumped < 0 ? position : jumped; return string.Join('.', labels); }
            if ((length & 0xc0) == 0xc0)
            {
                if (position >= packet.Length) throw new InvalidDataException("Truncated DNS pointer");
                int pointer = ((length & 0x3f) << 8) | packet[position++];
                if (pointer >= position - 2) throw new InvalidDataException("Forward DNS pointer");
                if (jumped < 0) jumped = position;
                position = pointer; continue;
            }
            if ((length & 0xc0) != 0 || position + length > packet.Length || (expanded += length + 1) > 255)
                throw new InvalidDataException("Invalid DNS label");
            labels.Add(new UTF8Encoding(false, true).GetString(packet, position, length)); position += length;
        }
    }
}

// A browse may receive PTR, SRV and A in separate, reordered UDP datagrams.
// Keep these records independently, honoring TTL, goodbye and cache-flush updates.
internal sealed class DnsServiceCache
{
    private sealed record Entry(DnsRecord Record, DateTimeOffset Expires, DateTimeOffset Seen);
    private readonly List<Entry> entries = [];
    private readonly object sync = new();
    internal void Clear() { lock (sync) entries.Clear(); }
    internal void Accept(byte[] packet, DateTimeOffset now)
    {
        var records = DnsPacket.Read(packet);
        lock (sync)
        {
            entries.RemoveAll(e => e.Expires <= now);
            foreach (var group in records.GroupBy(r => (Name: r.Name.ToLowerInvariant(), r.Type)))
            {
                var values = group.ToArray();
                if (values.Any(r => r.Flush && r.Ttl > 0))
                    entries.RemoveAll(e => e.Record.Name.Equals(group.Key.Name, StringComparison.OrdinalIgnoreCase) && e.Record.Type == group.Key.Type &&
                        !values.Any(r => Same(r, e.Record)));
                foreach (var record in values)
                {
                    entries.RemoveAll(e => Same(e.Record, record));
                    if (record.Ttl > 0) entries.Add(new(record, now.AddSeconds(Math.Min(record.Ttl, 4500)), now));
                }
            }
            // Bound memory even on a busy or hostile LAN.
            if (entries.Count > 2048) entries.RemoveRange(0, entries.Count - 2048);
        }
    }
    private static bool Same(DnsRecord a, DnsRecord b) => a.Type == b.Type && a.Port == b.Port &&
        a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) && a.Value.Equals(b.Value, StringComparison.OrdinalIgnoreCase);

    internal IReadOnlyList<(string Name, ushort Type)> Questions(DateTimeOffset now)
    {
        lock (sync)
        {
            return entries.Where(e => e.Expires > now).SelectMany(e => e.Record.Type switch
            {
                12 when DnsPacket.Services.Contains(e.Record.Name, StringComparer.OrdinalIgnoreCase) => new[] { (e.Record.Value, (ushort)33) },
                33 when DnsPacket.Services.Any(s => e.Record.Name.EndsWith("." + s, StringComparison.OrdinalIgnoreCase)) =>
                    new[] { (e.Record.Value, (ushort)1), (e.Record.Value, (ushort)28) },
                _ => Array.Empty<(string, ushort)>()
            }).Distinct().Take(40).ToArray();
        }
    }

    internal IReadOnlyList<MdnsService> Snapshot(DateTimeOffset now)
    {
        lock (sync)
        {
            entries.RemoveAll(e => e.Expires <= now);
            var result = new List<MdnsService>();
            foreach (var srv in entries.Where(e => e.Record.Type == 33).OrderByDescending(e => e.Seen))
            {
                string? service = DnsPacket.Services.FirstOrDefault(s => srv.Record.Name.EndsWith("." + s, StringComparison.OrdinalIgnoreCase));
                if (service is null) continue;
                if (!entries.Any(e => e.Record.Type == 12 && e.Record.Name.Equals(service, StringComparison.OrdinalIgnoreCase) &&
                    e.Record.Value.Equals(srv.Record.Name, StringComparison.OrdinalIgnoreCase))) continue;
                string instance = srv.Record.Name[..^(service.Length + 1)];
                if (instance.Length == 0) continue;
                foreach (var address in entries.Where(e => (e.Record.Type is 1 or 28) &&
                    e.Record.Name.Equals(srv.Record.Value, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Record.Type))
                {
                    string host = address.Record.Type == 28 ? $"[{address.Record.Value}]" : address.Record.Value;
                    try { result.Add(new(instance, service[..^6], Parsing.Endpoint($"{host}:{srv.Record.Port}"))); }
                    catch (ArgumentException) { }
                }
            }
            return result.Distinct().ToArray();
        }
    }
}
