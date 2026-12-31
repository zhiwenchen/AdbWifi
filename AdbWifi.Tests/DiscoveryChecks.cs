using AdbWifi.Core;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text;

static class DiscoveryChecks
{
    internal static async Task CheckUdp()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var local = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast &&
            n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).First(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Address;
        using var responder = new UdpClient(AddressFamily.InterNetwork);
        responder.ExclusiveAddressUse = false;
        responder.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        responder.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
        responder.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"), local);
        const string testName = "adb-DISCOVERY-TEST-only._adb-tls-connect._tcp.local";
        byte[] response = Packet(new(Kind, 12, 5, false, testName), new(testName, 33, 5, true, "discovery-test.local", 54321),
            new("discovery-test.local", 1, 5, true, "192.0.2.77"));
        var serving = Task.Run(async () =>
        {
            try
            {
                while (!deadline.IsCancellationRequested)
                {
                    var packet = await responder.ReceiveAsync(deadline.Token);
                    if (packet.RemoteEndPoint.Port == 5353 || packet.Buffer.Length < 12 || (packet.Buffer[2] & 0x80) != 0) continue;
                    await responder.SendAsync(response, packet.RemoteEndPoint, deadline.Token);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        });
        try
        {
            var found = await new MdnsDiscovery(Console.WriteLine).DiscoverAsync(deadline.Token);
            if (!found.Any(s => s.Name == "adb-DISCOVERY-TEST-only" && s.Endpoint == "192.0.2.77:54321"))
                throw new IOException("Native multicast query / unicast DNS response did not resolve fixture");
            Console.WriteLine("LIVE PASS native UDP multicast query and unicast response on adapter " + local);
        }
        finally { deadline.Cancel(); await serving; }
    }

    private const string Kind = "_adb-tls-connect._tcp.local";
    private const string Instance = "adb-PHONE-A-random." + Kind;
    private const string Host = "android-phone.local";
    private static DnsRecord Ptr(uint ttl = 120) => new(Kind, 12, ttl, false, Instance);
    private static DnsRecord Srv(ushort port = 43210, uint ttl = 120) => new(Instance, 33, ttl, true, Host, port);
    private static DnsRecord Address(string ip = "192.168.1.20", uint ttl = 120) => new(Host, 1, ttl, true, ip);

    internal static async Task Run(Func<string, Func<Task>, Task> test, Action<bool, string> check)
    {
        var now = DateTimeOffset.UtcNow;
        Task Sync(Action action) { action(); return Task.CompletedTask; }
        await test("native DNS reads compressed service records without adb", () => Sync(() =>
        {
            var packet = Packet(Ptr(), Srv(), Address());
            check(packet.Any(b => b == 0xc0), "fixture must use DNS compression");
            var parsed = DnsPacket.Read(packet);
            check(parsed.Count == 3 && parsed[1].Value == Host && parsed[1].Port == 43210, "compressed SRV not decoded");
            var cache = new DnsServiceCache(); cache.Accept(packet, now);
            check(cache.Snapshot(now).Single() == new MdnsService("adb-PHONE-A-random", "_adb-tls-connect._tcp", "192.168.1.20:43210"), "wrong resolved endpoint");
        }));
        await test("native DNS joins separate and reordered PTR SRV A datagrams", () => Sync(() =>
        {
            var cache = new DnsServiceCache();
            cache.Accept(Packet(Address()), now); cache.Accept(Packet(Srv()), now);
            check(cache.Snapshot(now).Count == 0, "unannounced service must not be exposed");
            cache.Accept(Packet(Ptr()), now);
            check(cache.Snapshot(now).Count == 1, "split records not joined");
            check(cache.Questions(now).Contains((Instance, (ushort)33)) && cache.Questions(now).Contains((Host, (ushort)1)), "missing targeted follow-up queries");
        }));
        await test("native DNS replaces a changed IP and TLS port immediately", () => Sync(() =>
        {
            var cache = new DnsServiceCache(); cache.Accept(Packet(Ptr(), Srv(), Address()), now);
            cache.Accept(Packet(Srv(45123), Address("192.168.1.99")), now.AddSeconds(1));
            check(cache.Snapshot(now.AddSeconds(1)).Single().Endpoint == "192.168.1.99:45123", "old IP/port survived cache flush");
        }));
        await test("native DNS preserves all addresses in one cache-flush update", () => Sync(() =>
        {
            var cache = new DnsServiceCache(); cache.Accept(Packet(Ptr(), Srv(), Address()), now);
            cache.Accept(Packet(Address("192.168.1.30"), Address("192.168.1.31")), now.AddSeconds(1));
            var services = cache.Snapshot(now.AddSeconds(1));
            check(services.Count == 2 && services.All(s => !s.Endpoint.StartsWith("192.168.1.20:")), "multi-address RR set corrupted");
        }));
        await test("native DNS TTL and goodbye remove stale services", () => Sync(() =>
        {
            var cache = new DnsServiceCache(); cache.Accept(Packet(Ptr(2), Srv(), Address()), now);
            check(cache.Snapshot(now.AddSeconds(3)).Count == 0, "expired PTR survived");
            cache.Accept(Packet(Ptr()), now.AddSeconds(4));
            check(cache.Snapshot(now.AddSeconds(4)).Count == 1, "fresh announcement not restored");
            cache.Accept(Packet(Ptr(0)), now.AddSeconds(5));
            check(cache.Snapshot(now.AddSeconds(5)).Count == 0, "goodbye ignored");
            cache.Clear(); check(cache.Snapshot(now).Count == 0, "network change did not clear cache");
        }));
        await test("native DNS rejects malformed packets atomically", () => Sync(() =>
        {
            byte[] good = Packet(Ptr(), Srv(), Address());
            var cache = new DnsServiceCache(); cache.Accept(good[..^1], now);
            check(cache.Snapshot(now).Count == 0, "partial malformed packet was cached");
            byte[] pointerLoop = new byte[24]; pointerLoop[2] = 0x84; pointerLoop[7] = 1; pointerLoop[12] = 0xc0; pointerLoop[13] = 12;
            check(DnsPacket.Read(pointerLoop).Count == 0, "cyclic DNS pointer accepted");
            var random = new Random(782);
            for (int i = 0; i < 1000; i++)
            {
                var noise = new byte[random.Next(0, 512)]; random.NextBytes(noise);
                cache.Accept(noise, now);
            }
            check(cache.Snapshot(now).Count == 0, "noise created a service");
            cache.Accept(good, now); check(cache.Snapshot(now).Count == 1, "receiver did not recover after bad packets");
        }));
        await test("native DNS query includes all ADB service types and resolution questions", () => Sync(() =>
        {
            byte[] query = DnsPacket.Query([(Instance, (ushort)33), (Host, (ushort)1)]);
            check(query[5] == 5 && query[2] == 0, "wrong DNS query header");
            string wire = Encoding.UTF8.GetString(query);
            check(wire.Contains("_adb-tls-pairing") && wire.Contains("_adb-tls-connect") && wire.Contains("android-phone"), "missing discovery question");
        }));
        await test("native DNS ignores unrelated services and supports global IPv6 records", () => Sync(() =>
        {
            var cache = new DnsServiceCache();
            cache.Accept(Packet(new("_http._tcp.local", 12, 120, false, "printer._http._tcp.local"),
                new("printer._http._tcp.local", 33, 120, true, Host, 80), Address()), now);
            check(cache.Snapshot(now).Count == 0, "unrelated service exposed");
            cache.Accept(Packet(Ptr(), Srv(), new(Host, 28, 120, true, "fd12::10")), now);
            check(cache.Snapshot(now).Any(s => s.Endpoint == "[fd12::10]:43210"), "IPv6 address not resolved");
        }));
        await test("changed address is tried before old IP and never calls adb mdns", async () =>
        {
            var profile = new Profile("PHONE-A", "GUID-A", "Phone", "192.168.1.10:5555", "", true);
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] == "devices" ? "" : a.Contains("ro.serialno") ? "PHONE-A" : "")));
            var discovery = new FixedDiscovery([new("adb-PHONE-A-new", "_adb-tls-connect._tcp", "192.168.1.20:43210")]);
            var manager = new ConnectionManager(backend, _ => { }, profile, discovery);
            await manager.RetryNowAsync(default);
            check(manager.Current?.Endpoint == "192.168.1.20:43210", "new address was not saved");
            check(backend.Calls.Single(a => a[0] == "connect")[1] == "192.168.1.20:43210", "attempted stale IP before fresh service");
            check(!backend.Calls.Any(a => a[0] == "mdns"), "discovery still depends on adb");
        });
        await test("discovered address must pass phone identity check before remembering", async () =>
        {
            var profile = new Profile("PHONE-A", "", "Phone", "192.168.1.10:5555", "", false);
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a.Contains("ro.serialno") ? "PHONE-B" : "")));
            var discovery = new FixedDiscovery([new("adb-PHONE-A-random", "_adb-tls-connect._tcp", "192.168.1.99:44444")]);
            var manager = new ConnectionManager(backend, _ => { }, profile, discovery);
            await manager.RetryNowAsync(default);
            check(manager.Current == profile, "unauthenticated mDNS changed target identity");
        });
        await test("discovery failure still permits saved address recovery", async () =>
        {
            var profile = new Profile("PHONE-A", "", "Phone", "192.168.1.10:5555", "", false);
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a.Contains("ro.serialno") ? "PHONE-A" : "")));
            var manager = new ConnectionManager(backend, _ => { }, profile, new FailedDiscovery());
            string state = ""; manager.StatusChanged += s => state = s.State;
            await manager.RetryNowAsync(default);
            check(state == "无线已连接", "mDNS failure blocked direct connection");
        });
        await test("QR native discovery works when adb mdns is unavailable", async () =>
        {
            var session = new QrPairingSession();
            var backend = new Fake((a, _, _, _) => Task.FromResult(a[0] == "pair"
                ? new CommandResult(0, "Successfully paired [guid=GUID-A]") : new CommandResult(1, "adb mdns unavailable")));
            var discovery = new FixedDiscovery([new(session.ServiceName, "_adb-tls-pairing._tcp", "192.168.1.20:33333"),
                new("adb-GUID-A", "_adb-tls-connect._tcp", "192.168.1.20:44444")]);
            string result = await QrPairing.WaitForScanAsync(backend, session, _ => { }, default, discovery);
            check(result == "192.168.1.20:44444" && backend.Calls.Count == 1 && backend.Calls[0][0] == "pair", "QR discovery used adb daemon");
        });
        await test("unlisted shared addresses are ignored without querying identity", async () =>
        {
            var profile = new Profile("PHONE-A", "", "Phone", "192.168.1.10:5555", "", true);
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[0] == "devices"
                ? "192.168.1.98:5555 device\n192.168.1.99:5555 device"
                : a[1] == "192.168.1.99:5555" ? "PHONE-A" : "PHONE-B")));
            var clock = new TestClock();
            var manager = new ConnectionManager(backend, _ => { }, profile, backend, timeProvider: clock);
            await manager.TickAsync(default); clock.Advance(TimeSpan.FromSeconds(3)); await manager.TickAsync(default);
            check(manager.Current == profile, "an unlisted target was adopted");
            check(backend.Calls.All(a => a[0] == "devices"), "an unlisted phone was contacted");
        });
        await test("fixed-port candidates stay in private LAN and respect smaller subnets", () => Sync(() =>
        {
            var ips = FixedPortDiscovery.Candidates(IPAddress.Parse("192.168.22.10"), 16).ToArray();
            check(ips.Length == 253 && ips.All(ip => ip.ToString().StartsWith("192.168.22.")) && !ips.Contains(IPAddress.Parse("192.168.22.10")), "scan exceeded local /24");
            ips = FixedPortDiscovery.Candidates(IPAddress.Parse("192.168.1.9"), 29).ToArray();
            check(ips.Length == 5 && ips.All(ip => ip.GetAddressBytes()[3] is >= 10 and <= 14), "scan crossed /29 boundary");
            foreach (string address in new[] { "8.8.8.8", "127.0.0.1", "169.254.1.1", "224.0.0.1", "::1" })
                check(!FixedPortDiscovery.Candidates(IPAddress.Parse(address), 24).Any(), "scan allowed a non-private IPv4 LAN");
        }));
        await test("native fixed-port probe recognizes real ADB header and rejects other services", async () =>
        {
            foreach (bool adb in new[] { true, false })
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var server = new TcpListener(IPAddress.Loopback, 0); server.Start();
                try
                {
                    var replying = Task.Run(async () =>
                    {
                        using var client = await server.AcceptTcpClientAsync(deadline.Token);
                        var stream = client.GetStream();
                        byte[] header = new byte[24]; await stream.ReadExactlyAsync(header, deadline.Token);
                        check(header.AsSpan(0, 4).SequenceEqual("CNXN"u8), "probe did not initiate native ADB handshake");
                        byte[] payload = new byte[BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12))];
                        await stream.ReadExactlyAsync(payload, deadline.Token);
                        check(Encoding.UTF8.GetString(payload) == "host::\0", "probe sent unexpected authentication data");
                        byte[] response = new byte[24]; (adb ? "AUTH"u8 : "HTTP"u8).CopyTo(response);
                        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(20), ~BinaryPrimitives.ReadUInt32LittleEndian(response));
                        await stream.WriteAsync(response, deadline.Token);
                    });
                    bool found = await FixedPortDiscovery.ProbeAsync((IPEndPoint)server.LocalEndpoint, deadline.Token);
                    await replying;
                    check(found == adb, "probe accepted a non-ADB service or missed ADB");
                }
                finally { server.Stop(); }
            }
        });
        await test("automatic recovery ignores old IP, unrelated announcements and deleted addresses", async () =>
        {
            const string removed = "192.168.1.99:5555";
            var profile = new Profile("PHONE-A", "", "Phone", "192.168.1.10:5555", "", true);
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, "")));
            var discovery = new FixedDiscovery([new("adb-PHONE-B", "_adb._tcp", "192.168.1.11:5555"),
                new("adb-PHONE-A", "_adb._tcp", removed)]);
            var clock = new TestClock();
            var manager = new ConnectionManager(backend, _ => { }, profile, discovery, [removed], clock);
            await manager.TickAsync(default); clock.Advance(TimeSpan.FromSeconds(3)); await manager.TickAsync(default);
            check(backend.Calls.All(a => a[0] == "devices"), "an unverified or removed IP was contacted");
            manager = new ConnectionManager(backend, _ => { }, profile, discovery, [profile.Endpoint]);
            await manager.RetryNowAsync(default);
            check(manager.RetryPaused && backend.Calls.All(a => a[0] == "devices"), "deleted target retried");
        });
        await test("manual fixed-port connection is classified without mDNS", async () =>
        {
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0, a[^1] switch
            {
                "ro.serialno" => "PHONE-A", "service.adb.tcp.port" => "5555", _ => ""
            })));
            var manager = new ConnectionManager(backend, _ => { }, discovery: new FixedDiscovery([]));
            await manager.ConnectManualAsync("192.168.1.10:5555", null, null, default);
            check(manager.Current?.Legacy == true, "manually entered traditional port cannot use IP recovery");
        });
        await test("only the saved alias is checked when other ADB aliases are online", async () =>
        {
            var profile = new Profile("PHONE-A", "GUID-A", "Phone", "192.168.1.10:44444", "adb-GUID-A", false);
            var backend = new Fake((a, _, _, _) => Task.FromResult(new CommandResult(0,
                a[0] == "devices" ? "adb-OTHER._adb-tls-connect._tcp device\nadb-GUID-A._adb-tls-connect._tcp device" : "PHONE-A")));
            var manager = new ConnectionManager(backend, _ => { }, profile, new FixedDiscovery([]));
            await manager.TickAsync(default);
            check(backend.Calls.Count(a => a.Contains("ro.serialno")) == 1 &&
                backend.Calls.Where(a => a[0] == "-s").All(a => a[1] == "adb-GUID-A._adb-tls-connect._tcp"), "queried unrelated alias");
            check(!backend.Calls.Any(a => a[0] is "connect" or "disconnect"), "alias recovery rebuilt an existing connection");
        });
    }

    private sealed class FixedDiscovery(IReadOnlyList<MdnsService> services) : IServiceDiscovery
    { public Task<IReadOnlyList<MdnsService>> DiscoverAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(services); } }
    private sealed class FailedDiscovery : IServiceDiscovery
    { public Task<IReadOnlyList<MdnsService>> DiscoverAsync(CancellationToken ct) => throw new IOException("simulated UDP failure"); }
    // Independent fixture encoder, including DNS compression in owner and RDATA names.
    private static byte[] Packet(params DnsRecord[] records)
    {
        using var output = new MemoryStream(); output.Write(new byte[12]);
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void U16(ushort value) => output.Write([(byte)(value >> 8), (byte)value]);
        void Name(string value)
        {
            string[] labels = value.Split('.');
            for (int i = 0; i < labels.Length; i++)
            {
                string suffix = string.Join('.', labels.Skip(i));
                if (names.TryGetValue(suffix, out int pointer)) { U16((ushort)(0xc000 | pointer)); return; }
                names[suffix] = (int)output.Position;
                byte[] bytes = Encoding.UTF8.GetBytes(labels[i]); output.WriteByte((byte)bytes.Length); output.Write(bytes);
            }
            output.WriteByte(0);
        }
        foreach (var record in records)
        {
            Name(record.Name); U16(record.Type); U16((ushort)(record.Flush ? 0x8001 : 1));
            byte[] ttl = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(ttl, record.Ttl); output.Write(ttl);
            long lengthAt = output.Position; U16(0); long start = output.Position;
            if (record.Type == 33) { U16(0); U16(0); U16(record.Port); Name(record.Value); }
            else if (record.Type == 12) Name(record.Value);
            else output.Write(IPAddress.Parse(record.Value).GetAddressBytes());
            long end = output.Position; output.Position = lengthAt; U16((ushort)(end - start)); output.Position = end;
        }
        byte[] packet = output.ToArray(); packet[2] = 0x84; BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6, 2), (ushort)records.Length); return packet;
    }
}
