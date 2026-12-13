using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using System.Runtime.InteropServices;

namespace ResDock;

internal record ConnectionOptions(bool Clipboard = false, bool Automatic = false, bool Handoff = false);
internal record Incoming(string Text, DateTime Expires, string Token);

internal sealed class Connections(string directory)
{
    string Store => Path.Combine(directory, "connections.json");
    readonly object gate = new();
    readonly ConcurrentDictionary<string, ConnectionOptions> permissions = new();
    readonly ConcurrentDictionary<(string, string), Incoming> incoming = new();
    readonly ConcurrentDictionary<string, DateTime> seen = new();
    internal ConnectionOptions Options(string id) => permissions.GetValueOrDefault(id) ?? new();
    internal void Load()
    {
        if (!File.Exists(Store)) return;
        try
        {
            foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, ConnectionOptions>>(File.ReadAllText(Store)) ?? [])
                if (pair.Value != null) permissions[pair.Key] = pair.Value.Clipboard ? pair.Value : pair.Value with { Automatic = false };
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
    }

    internal void Configure(string id, ConnectionOptions value)
    {
        lock (gate)
        {
            if (!value.Clipboard) value = value with { Automatic = false };
            var next = new Dictionary<string, ConnectionOptions>(permissions);
            if (value == new ConnectionOptions()) next.Remove(id);
            else next[id] = value;
            File.WriteAllText(Store + ".tmp", JsonSerializer.Serialize(next));
            File.Move(Store + ".tmp", Store, true);
            if (!value.Clipboard) incoming.TryRemove((id, "clipboard"), out _);
            if (!value.Handoff) incoming.TryRemove((id, "handoff"), out _);
            if (next.ContainsKey(id)) permissions[id] = value;
            else permissions.TryRemove(id, out _);
        }
    }

    internal Incoming? Latest(string id, string type)
    {
        if (!incoming.TryGetValue((id, type), out var item)) return null;
        if (item.Expires > DateTime.UtcNow) return item;
        incoming.TryRemove(new KeyValuePair<(string, string), Incoming>((id, type), item));
        return null;
    }

    internal static FileRequest Packet(string type, string value, bool automatic = false)
    {
        if (value.Length is 0 or > 3000) throw new IOException("Send between 1 and 3,000 characters.");
        return new(type, "", value, Modified: DateTime.UtcNow.Ticks, Token: Guid.NewGuid().ToString("N"),
            Hash: automatic ? "auto" : null);
    }

    internal FileReply Receive(string id, FileRequest request)
    {
        lock (gate) return ReceiveLocked(id, request);
    }

    FileReply ReceiveLocked(string id, FileRequest request)
    {
        var policy = Options(id);
        if (request.Op == "clipboard" ? !policy.Clipboard || (request.Hash == "auto" && !policy.Automatic) :
            request.Op != "handoff" || !policy.Handoff) throw new IOException("This feature is off on the receiving PC.");
        var now = DateTime.UtcNow;
        if (request.Name is not { Length: > 0 and <= 3000 } text ||
            !Guid.TryParseExact(request.Token, "N", out _) || request.Modified < now.AddMinutes(-2).Ticks ||
            request.Modified > now.AddSeconds(30).Ticks) throw new IOException("Invalid or expired message.");
        if (request.Op == "handoff" && (!Path.IsPathFullyQualified(text) || !char.IsAsciiLetter(text[0])))
            throw new IOException("Choose a drive folder.");
        foreach (var entry in seen.Where(x => x.Value < now)) seen.TryRemove(entry.Key, out _);
        if (seen.Count > 500 || !seen.TryAdd(request.Token!, now.AddMinutes(3))) throw new IOException("Duplicate or rate limited.");
        var item = new Incoming(text, now.AddMinutes(2), request.Token!);
        incoming[(id, request.Op)] = item;
        if (request.Op == "clipboard" && request.Hash == "auto") AutoReceived?.Invoke(id, item);
        return new(Value: "received");
    }

    internal event Action<string, Incoming>? AutoReceived;
    internal void Expire()
    {
        foreach (var key in incoming.Keys) Latest(key.Item1, key.Item2);
    }
    internal void Forget(string id) => Configure(id, new());
}

internal sealed class ClipboardBridge : IDisposable
{
    [DllImport("user32")] static extern uint GetClipboardSequenceNumber();
    readonly LanService service;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    uint previous;
    bool disposed;
    internal ClipboardBridge(LanService service)
    {
        this.service = service;
        previous = GetClipboardSequenceNumber();
        service.Connections.AutoReceived += Receive;
        timer.Tick += Tick;
        timer.Start();
    }
    internal static string ReadText()
    {
        var data = Clipboard.GetDataObject();
        if (data == null || data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") ||
            data.GetDataPresent("CanIncludeInClipboardHistory") || data.GetDataPresent("CanUploadToCloudClipboard"))
            throw new IOException("This clipboard item is marked private.");
        if (!Clipboard.ContainsText()) throw new IOException("Copy plain text first.");
        return Clipboard.GetText();
    }
    internal void Apply(string value)
    {
        Clipboard.SetText(value);
        previous = GetClipboardSequenceNumber();
    }
    void Receive(string id, Incoming item) => dispatcher.InvokeAsync(() =>
    {
        if (disposed || !service.Connections.Options(id).Automatic || service.Connections.Latest(id, "clipboard") != item ||
            !service.Paired.Any(p => p.Id == id)) return;
        try { Apply(item.Text); } catch (COMException) { }
    });
    void Tick(object? sender, EventArgs e)
    {
        service.Connections.Expire();
        var sequence = GetClipboardSequenceNumber();
        if (sequence == previous) return;
        previous = sequence;
        var targets = service.Paired.Where(p => service.Connections.Options(p.Id).Automatic).ToArray();
        if (targets.Length == 0) return;
        try
        {
            var packet = Connections.Packet("clipboard", ReadText(), true);
            foreach (var peer in targets) _ = Send(peer, packet);
        }
        catch (Exception ex) when (ex is IOException or COMException or InvalidOperationException) { }
    }
    async Task Send(Peer peer, FileRequest packet)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await service.Call(peer, packet, null, timeout.Token); }
        catch (Exception) { /* No retries or offline queue for clipboard data. */ }
    }
    public void Dispose()
    {
        disposed = true;
        timer.Stop();
        service.Connections.AutoReceived -= Receive;
    }
}
