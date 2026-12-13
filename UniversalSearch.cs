using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace ResDock;

internal sealed class SearchIndex(string[]? folders = null) : IDisposable
{
    readonly List<FileSystemWatcher> watchers = [];
    readonly object gate = new();
    readonly SemaphoreSlim scanning = new(1);
    string[]? apps;
    FileEntry[]? entries;
    readonly HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);
    int revision;
    internal int Revision => Volatile.Read(ref revision);
    internal int IncrementalRefreshes { get; private set; }
    string[] Roots() => folders ?? SmartSearch.Roots();
    void Changed(string? path)
    {
        lock (gate)
        {
            revision++;
            texts = null;
            if (entries == null) return;
            if (path == null || changed.Count >= 128 || entries.Length == 30000)
            { entries = null; changed.Clear(); return; }
            if (Path.GetDirectoryName(path) is { } parent) changed.Add(parent);
        }
    }

    FileEntry[]? RefreshFolders(FileEntry[] snapshot, string[] parents, CancellationToken token)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var dirty = parents.ToHashSet(comparer);
        var known = snapshot.Where(f => f.Folder).Select(f => f.FullPath).Concat(Roots()).ToHashSet(comparer);
        var next = new List<FileEntry>(snapshot.Length);
        var previous = new HashSet<string>(comparer);
        foreach (var item in snapshot)
        {
            if (!dirty.Contains(Path.GetDirectoryName(item.FullPath)!)) next.Add(item);
            else if (item.Folder) previous.Add(item.FullPath);
        }
        var current = new HashSet<string>(comparer);
        foreach (string path in parents)
        {
            token.ThrowIfCancellationRequested();
            if (!known.Contains(path)) return null;
            FileEntry[] children;
            try { children = FileHost.List(path, token: token); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
            foreach (var child in children)
            {
                if (child.Folder) current.Add(child.FullPath);
                next.Add(child);
            }
        }
        // A renamed subtree or changed search boundary requires a fresh walk.
        if (!previous.SetEquals(current) || next.Count > 30000) return null;
        IncrementalRefreshes++;
        return next.ToArray();
    }
    bool enabled, disposed;
    internal bool ContentEnabled { get; private set; }
    Dictionary<string,string>? texts;
    internal static Dictionary<string,string> ReadText(IEnumerable<FileEntry> items, CancellationToken ct)
    {
        var values = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        long budget = 8 * 1024 * 1024;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if (item.Folder || item.Length is <= 0 or > 65536 || item.Length > budget ||
                Path.GetExtension(item.Name).ToLowerInvariant() is not (".txt" or ".md" or ".csv" or ".log" or ".cs" or ".py")) continue;
            try
            {
                using var file = File.OpenRead(FileHost.Local(item.FullPath));
                if (file.Length != item.Length) continue;
                var bytes = new byte[item.Length];
                file.ReadExactly(bytes);
                budget -= item.Length;
                values[item.FullPath] = (string)QuickLook.Decode(item.Name, bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return values;
    }
    internal string[] Apps(CancellationToken ct)
    {
        if (apps != null) return apps;
        var roots = new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms }
            .Select(f => Environment.GetFolderPath(f)).Where(p => p.Length > 2 && char.IsAsciiLetter(p[0]));
        return apps = SmartSearch.Walk(roots, ct, 5000).Where(f => !f.Folder && f.FullPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.FullPath).ToArray();
    }
    internal void Enable(bool value, bool content = false)
    {
        lock (gate)
        {
            if (enabled == value && ContentEnabled == content) return;
            ContentEnabled = content;
            texts = null;
            enabled = value;
            revision++;
            entries = null;
            foreach (var w in watchers) w.Dispose();
            watchers.Clear();
            if (!value && !content) return;
            changed.Clear();
            foreach (var root in Roots())
            {
                try
                {
                    var watcher = new FileSystemWatcher(FileHost.Local(root)) { IncludeSubdirectories = true };
                    watcher.Created += (_, e) => Changed(e.FullPath);
                    watcher.Changed += (_, e) => Changed(e.FullPath);
                    watcher.Deleted += (_, e) => Changed(e.FullPath);
                    watcher.Renamed += (_, e) => { Changed(e.OldFullPath); Changed(e.FullPath); };
                    watcher.Error += (_, _) => Changed(null);
                    watchers.Add(watcher);
                    watcher.EnableRaisingEvents = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        }
    }
    internal async Task<FileEntry[]> Find(string text, CancellationToken token)
    {
        await scanning.WaitAsync(token);
        try
        {
            return await Task.Run(() =>
            {
                FileEntry[]? snapshot;
                int version;
                string[] parents;
                Dictionary<string,string>? index;
                bool requested = new SmartSearch(text).Content;
                lock (gate)
                {
                    if (requested && !ContentEnabled) return Array.Empty<FileEntry>();
                    snapshot = entries;
                    parents = changed.ToArray();
                    version = revision;
                    index = texts;
                }
                if (snapshot == null || parents.Length > 0)
                {
                    if (snapshot != null) snapshot = RefreshFolders(snapshot, parents, token);
                    snapshot ??= SmartSearch.Walk(Roots(), token).ToArray();
                    lock (gate)
                    {
                        if (!disposed && enabled && revision == version)
                        { entries = snapshot; changed.Clear(); }
                    }
                }
                if (requested && index == null)
                {
                    index = ReadText(snapshot, token);
                    lock (gate)
                    {
                        if (!ContentEnabled || version != revision || disposed) return Array.Empty<FileEntry>();
                        texts = index;
                    }
                }
                return new SmartSearch(text, FilesLibrary.Load().Labels, index).Find(snapshot);
            }, token);
        }
        finally { scanning.Release(); }
    }
    public void Dispose() { disposed = true; Enable(false); }
}

public partial class DockWindow
{
    SearchWindow? search;
    internal SearchIndex Index { get; } = new();
    internal Task<FileEntry[]> SearchFiles(string text, CancellationToken ct) => Index.Find(text, ct);
    void OpenSearch(object sender, RoutedEventArgs e) => SearchDesktop();
    void NativeSearch(object sender, System.Windows.Input.MouseButtonEventArgs e) { e.Handled = true; Send('S'); }
    internal void SearchDesktop()
    {
        if (components == null) return;
        if (search != null) { search.Close(); return; }
        search = new SearchWindow(this, components);
        search.Closed += (_, _) => search = null;
        search.Show();
        search.Activate();
    }

    internal IEnumerable<SearchResult> ImmediateResults(string text)
    {
        bool Match(string item) => item.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (Match("Window overview")) yield return new("\uE7F4", "Window overview", "Switch, tile and restore layouts", "ResDock", Overview);
        if (Match("Dock settings")) yield return new("\uE713", "Dock settings", "Appearance, desktop and sharing", "ResDock", ShowSettings);
        if (components != null && (components.Enabled.DesktopOverlay || components.Enabled.LanSharing))
        {
            if (Match("Browse files")) yield return new("\uE8B7", "Browse files", "Local and paired drives", "ResDock", () => components.Browse(""));
            if (Match("Transfer centre")) yield return new("\uE896", "Transfer centre", "Queue, speed and history", "ResDock", components.Transfers);
        }
        foreach (var window in Latest?.Windows ?? [])
            if (Match(window.Title)) yield return new("\uE7F4", window.Title, Pins.Label(window.Path), "Window", () => Activate(window));
        foreach (string pin in pins.Where(p => Match(Pins.Label(p))))
            yield return new("\uE718", Pins.Label(pin), pin, "Pinned", () => Launch(overlay.LaunchPath(pin)));
        if (text.Length > 2 && char.IsAsciiLetter(text[0]) && Path.IsPathFullyQualified(text))
            yield return new("\uE8B7", text, "Open local path", "Path", () =>
            {
                string local = FileHost.Local(text);
                if (components != null && Directory.Exists(local)) components.OpenFolder(null, local);
                else Launch(local);
            });
    }
}

internal sealed partial class Components
{
    const int SearchKey = 0x5247;
    string? registered;
    readonly Dictionary<Guid, TaskCompletionSource<FileEntry[]>> searches = [];
    internal event Action? PeersChanged;
    internal void Transfers() => Send("transfer", new("transfers"));
    internal void ConfigureSearch(string name)
    {
        if (registered == name || handle == 0) return;
        if (registered != null) UnregisterHotKey(handle, SearchKey);
        registered = null;
        uint mods = name == "Ctrl+Shift+Space" ? 6u : 3u;
        if (name != "Off" && RegisterHotKey(handle, SearchKey, mods | 0x4000, 32)) registered = name;
    }
    internal IEnumerable<Peer> Matching(string? machine) => devices.Where(p => machine == "*" ||
        string.Equals(p.Name, machine, StringComparison.OrdinalIgnoreCase));
    internal async Task<FileEntry[]> SearchPeer(Peer peer, string text, CancellationToken ct)
    {
        if (!Enabled.LanSharing || devices.All(d => d.Id != peer.Id)) return [];
        var id = Guid.NewGuid();
        var task = searches[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Send("transfer", new("request", Source: peer.Id, Id: id, Target: "search", Request: new("search", "", text)));
            return await task.Task.WaitAsync(TimeSpan.FromSeconds(12), ct);
        }
        finally
        {
            searches.Remove(id);
            if (!task.Task.IsCompleted) children.GetValueOrDefault("transfer")?.Pipe.Send(new("cancel", Id: id));
        }
    }
    internal void SaveQuery(string query, Peer? peer) => Send("desktop", new("portal", Source: peer?.Id, Path: "", Paths: [query]));
    internal void OpenFolder(Peer? peer, string path)
    {
        if (active) Send("files", new("browse", Source: peer?.Id, Path: path));
        else if (peer == null) DockWindow.Launch(path);
    }
    internal void OpenResult(Peer? peer, FileEntry file)
    {
        if (file.Folder) OpenFolder(peer, file.FullPath);
        else if (peer != null) Send("transfer", new("copy", Source: peer.Id, Paths: [file.FullPath], Id: Guid.NewGuid()));
        else DockWindow.Launch(file.FullPath);
    }
}
