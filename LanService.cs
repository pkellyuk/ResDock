using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Buffers.Binary;

namespace ResDock;

internal record Peer(string Id, string Name, string Address, int Port, DateTime Seen)
{
    public string ShortId => Id[..16];
    public override string ToString() => $"{Name}   ·   {Address}   ·   {ShortId}";
}

internal sealed class LanService : IDisposable
{
    const int Port = 47836;
    readonly CancellationTokenSource stop = new();
    readonly TcpListener listener;
    readonly UdpClient? discovery;
    readonly X509Certificate2 identity;
    readonly string trustFile;
    readonly string? fixtureFolder;
    readonly ConcurrentDictionary<string, Peer> nearby = new();
    readonly ConcurrentDictionary<string, Peer> paired = new();
    readonly ConcurrentDictionary<string, CancellationTokenSource> peerLifetimes = new();
    CancellationToken TrustLifetime(string id)
    {
        var lifetime = peerLifetimes.GetOrAdd(id, _ => new());
        if (!paired.ContainsKey(id)) throw new IOException("This device is no longer paired.");
        return lifetime.Token;
    }
    readonly SemaphoreSlim capacity = new(16);
    readonly FileHost host = new();
    internal Connections Connections { get; }
    internal Peer Self { get; }
    internal IEnumerable<Peer> Paired
    {
        get
        {
            foreach (var group in paired.Values.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            foreach (var entry in group)
            {
                var peer = group.Count() > 1 ? entry with { Name = $"{entry.Name} · {entry.ShortId[..8]}" } : entry;
                yield return nearby.TryGetValue(peer.Id, out var current)
                    ? peer with { Address = current.Address, Seen = current.Seen } : peer;
            }
        }
    }
    internal IEnumerable<Peer> Visible => nearby.Values.Where(p => DateTime.UtcNow - p.Seen < TimeSpan.FromSeconds(18) && !Trusted(p));
    internal bool Trusted(Peer p) => paired.ContainsKey(p.Id);
    internal string Match(Peer p) => Convert.ToHexString(SHA256.HashData(
        Convert.FromHexString(string.Concat(new[] { Self.Id, p.Id }.Order(StringComparer.Ordinal)))))[..20];

    internal LanService(string? testRoot = null, bool advertise = false)
    {
        var root = testRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResDock");
        Directory.CreateDirectory(root);
        Connections = new Connections(root);
        Connections.Load();
        trustFile = Path.Combine(root, "paired.json");
        if (File.Exists(trustFile))
            foreach (var p in JsonSerializer.Deserialize<Peer[]>(File.ReadAllBytes(trustFile)) ?? [])
                paired[p.Id] = p;
        string file = Path.Combine(root, "identity.bin");
        if (!File.Exists(file))
        {
            using var key = RSA.Create(3072);
            var request = new CertificateRequest("CN=ResDock", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            var data = cert.Export(X509ContentType.Pfx);
            File.WriteAllBytes(file, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
            CryptographicOperations.ZeroMemory(data);
        }
        var pfx = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
        identity = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
        CryptographicOperations.ZeroMemory(pfx);
        bool test = testRoot != null && !advertise;
        if (test) fixtureFolder = root;
        listener = new TcpListener(test ? IPAddress.Loopback : IPAddress.Any, test ? 0 : Port);
        try
        {
            listener.Start();
            Self = new(identity.GetCertHashString(HashAlgorithmName.SHA256), Environment.MachineName,
                test ? "127.0.0.1" : "", ((IPEndPoint)listener.LocalEndpoint).Port, DateTime.UtcNow);
            if (!test)
            {
                discovery = new UdpClient(Port) { EnableBroadcast = true };
                _ = Task.Run(Advertise);
                _ = Task.Run(Discover);
            }
            _ = Task.Run(Listen);
        }
        catch { Dispose(); throw; }
    }

    internal void Pair(Peer peer, bool allow)
    {
        var next = paired.Values.Where(p => p.Id != peer.Id).ToList();
        if (allow)
        {
            // Pairing afresh never re-enables a previous clipboard policy.
            if (!Trusted(peer) && Connections.Options(peer.Id) != new ConnectionOptions()) Connections.Forget(peer.Id);
            next.Add(peer);
        }
        File.WriteAllBytes(trustFile + ".tmp", JsonSerializer.SerializeToUtf8Bytes(next));
        File.Move(trustFile + ".tmp", trustFile, true);
        if (allow) paired[peer.Id] = peer;
        else
        {
            paired.TryRemove(peer.Id, out _);
            if (peerLifetimes.TryRemove(peer.Id, out var lifetime)) lifetime.Cancel();
            host.Revoke(peer.Id);
            Connections.Forget(peer.Id);
        }
    }

    static IEnumerable<(uint Net, uint Mask)> Networks()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily != AddressFamily.InterNetwork || a.PrefixLength is < 8 or > 30) continue;
                uint ip = Number(a.Address), mask = Number(a.IPv4Mask);
                if (ip >> 24 == 10 || ip >> 20 == 0xAC1 || ip >> 16 == 0xC0A8 || ip >> 16 == 0xA9FE)
                    yield return (ip & mask, mask);
            }
        }
    }
    static uint Number(IPAddress a) => BinaryPrimitives.ReadUInt32BigEndian(a.GetAddressBytes());
    bool Local(IPAddress a) => discovery == null ? IPAddress.IsLoopback(a) :
        a.AddressFamily == AddressFamily.InterNetwork && Networks().Any(n => (Number(a) & n.Mask) == n.Net);

    internal int Announcements { get; private set; }
    async Task Advertise()
    {
        using var sender = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        var message = System.Text.Encoding.UTF8.GetBytes($"ResDock1|{Self.Id}|{Self.Name}");
        while (!stop.IsCancellationRequested)
        {
            try
            {
                foreach (var (net, mask) in Networks())
                {
                    var bytes = new byte[4];
                    BinaryPrimitives.WriteUInt32BigEndian(bytes, net | ~mask);
                    await sender.SendAsync(message, new IPEndPoint(new IPAddress(bytes), Port), stop.Token);
                    Announcements++;
                }
                foreach (var p in nearby.Values)
                    if (DateTime.UtcNow - p.Seen > TimeSpan.FromMinutes(1)) nearby.TryRemove(p.Id, out _);
            }
            catch (Exception e) when (e is SocketException or NetworkInformationException) { }
            await Task.Delay(4000, stop.Token);
        }
    }

    async Task Discover()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var msg = await discovery!.ReceiveAsync(stop.Token);
                if (msg.Buffer.Length > 180 || !Local(msg.RemoteEndPoint.Address)) continue;
                var parts = System.Text.Encoding.UTF8.GetString(msg.Buffer).Split('|');
                if (parts is not ["ResDock1", var id, var name] || id.Length != 64 || !id.All(char.IsAsciiHexDigit) ||
                    id == Self.Id || name.Length is 0 or > 63 || name.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_')) continue;
                if (nearby.Count < 128 || paired.ContainsKey(id) || nearby.ContainsKey(id))
                    nearby[id] = new(id, name, msg.RemoteEndPoint.Address.ToString(), Port, DateTime.UtcNow);
            }
            catch (Exception e) when (e is SocketException or NetworkInformationException) { await Task.Delay(500, stop.Token); }
        }
    }

    async Task Listen()
    {
        while (!stop.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(stop.Token);
            if (!capacity.Wait(0)) { client.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try { using (client) await Handle(client); }
                catch (Exception e) { System.Diagnostics.Debug.WriteLine(e.Message); }
                finally { capacity.Release(); }
            });
        }
    }

    async Task Handle(TcpClient client)
    {
        if (!Local(((IPEndPoint)client.Client.RemoteEndPoint!).Address)) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        string? id = null;
        using var tls = new SslStream(client.GetStream(), false, (_, cert, _, _) =>
        {
            id = cert?.GetCertHashString(HashAlgorithmName.SHA256);
            return id != null && paired.ContainsKey(id);
        });
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = identity, ClientCertificateRequired = true, AllowTlsResume = false
        }, ct);
        if (!tls.IsMutuallyAuthenticated || id == null || !paired.ContainsKey(id)) return;
        using var revoke = TrustLifetime(id).Register(timeout.Cancel);
        var request = await Read<FileRequest>(tls, ct, 32768);
        FileReply reply;
        byte[]? output;
        try
        {
            if (!paired.ContainsKey(id)) return;
            if (fixtureFolder != null && request is { Op: "search", Path: "" })
                request = request with { Path = fixtureFolder };
            if (request.Op is "clipboard" or "handoff")
            {
                reply = Connections.Receive(id, request);
                output = null;
            }
            else (reply, output) = await host.Execute(id, request, tls, ct);
        }
        catch (Exception ex) { reply = new(Error: ex.Message); output = null; }
        if (request.Pages && request.Op is "list" or "contents")
        {
            foreach (var frame in reply.Frames()) await Write(tls, frame, ct);
        }
        else await Write(tls, reply, ct);
        if (output != null) await tls.WriteAsync(output, ct);
    }

    internal async Task<FileReply> Call(Peer peer, FileRequest request, byte[]? data, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, token, TrustLifetime(peer.Id));
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        if (!Trusted(peer)) throw new IOException("This device is no longer paired.");
        var address = IPAddress.Parse(nearby.GetValueOrDefault(peer.Id)?.Address ?? peer.Address);
        if (!Local(address)) throw new IOException("Device is outside the local network.");
        using var client = new TcpClient();
        await client.ConnectAsync(address, peer.Port, ct);
        using var tls = new SslStream(client.GetStream(), false, (_, cert, _, _) =>
            cert?.GetCertHashString(HashAlgorithmName.SHA256) == peer.Id && Trusted(peer));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "ResDock", ClientCertificates = new X509CertificateCollection { identity },
            LocalCertificateSelectionCallback = (_, _, _, _, _) => identity, AllowTlsResume = false
        }, ct);
        if (!tls.IsMutuallyAuthenticated) throw new IOException("Complete pairing on both PCs.");
        if (request.Op is "list" or "contents") request = request with { Pages = true };
        await Write(tls, request, ct);
        if (data != null) await tls.WriteAsync(data, ct);
        Task<FileReply> ReadFrame() => Read<FileReply>(tls, ct, 16 * 1024 * 1024);
        var result = await ReadFrame();
        if (result.More && !request.Pages) throw new IOException("Unexpected multi-page reply.");
        if (result.More) result = await result.Assemble(ReadFrame, ct);
        if (result.Error != null) throw new IOException(result.Error);
        if (request.Op == "read")
        {
            result.Data = new byte[request.Size];
            await tls.ReadExactlyAsync(result.Data, ct);
        }
        return result;
    }

    internal static async Task Write<T>(Stream s, T value, CancellationToken ct)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        await s.WriteAsync(BitConverter.GetBytes(bytes.Length), ct);
        await s.WriteAsync(bytes, ct);
    }
    internal static async Task<T> Read<T>(Stream s, CancellationToken ct, int max) where T : class
    {
        byte[] header = new byte[4];
        await s.ReadExactlyAsync(header, ct);
        int length = BitConverter.ToInt32(header);
        if (length <= 0 || length > max) throw new IOException("Invalid message length.");
        byte[] bytes = new byte[length];
        await s.ReadExactlyAsync(bytes, ct);
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new IOException("Missing message.");
    }
    public void Dispose()
    {
        stop.Cancel();
        discovery?.Dispose();
        listener.Stop();
        host.Dispose();
        identity.Dispose();
    }
}
