using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ResDock;

internal record LocationRef(string? Folder, string? DeviceId, string Name)
{
    internal static LocationRef From(FileView pane) => new(pane.Folder, pane.Device?.Id, pane.Location.Text);
    internal Peer? Resolve(FileSession session) => DeviceId == null ? null :
        session.Peers.FirstOrDefault(p => p.Id == DeviceId) ?? throw new IOException("Unavailable paired location · " + Name);
    internal bool Same(LocationRef other) => DeviceId == other.DeviceId && string.Equals(Folder, other.Folder, StringComparison.OrdinalIgnoreCase);
}
internal record FileLabel(string Tag, string Color);
internal record FileWorkspace(LocationRef[] Left, LocationRef[] Right);
internal sealed class FilesLibrary
{
    public List<LocationRef> Bookmarks { get; set; } = [];
    public List<LocationRef> Recent { get; set; } = [];
    public Dictionary<string, FileLabel> Labels { get; set; } = [];
    public Dictionary<string, string> Views { get; set; } = [];
    public Dictionary<string, FolderPlacement> Positions { get; set; } = [];
    public FileWorkspace? Saved { get; set; }
    internal static string Store => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResDock", "files.json");
    internal static FilesLibrary Load(string? store = null)
    {
        try
        {
            store ??= Store;
            if (File.Exists(store) && JsonSerializer.Deserialize<FilesLibrary>(File.ReadAllText(store)) is
                { Bookmarks: not null, Recent: not null, Labels: not null, Views: not null } saved)
            {
                saved.Positions ??= [];
                return saved;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }
}

internal sealed partial class FileSession
{
    internal string DataRoot => testRoot ?? Maintenance.Root;
    string LibraryStore => Path.Combine(DataRoot, "files.json");
    FilesLibrary? library;
    internal FilesLibrary Library => library ??= role == "files" ? FilesLibrary.Load(LibraryStore) : new();
    internal void SaveLibrary()
    {
        if (role != "files" || library == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LibraryStore)!);
            File.WriteAllText(LibraryStore + ".tmp", JsonSerializer.Serialize(Library));
            File.Move(LibraryStore + ".tmp", LibraryStore, true);
        }
        catch (Exception ex) { Health.Log(role, ex.GetType().Name); }
    }
    internal void Remember(LocationRef entry)
    {
        Library.Recent.RemoveAll(x => x.Same(entry));
        Library.Recent.Insert(0, entry);
        if (Library.Recent.Count > 15) Library.Recent.RemoveRange(15, Library.Recent.Count - 15);
        SaveLibrary();
    }
}

internal partial class FileWindow
{
    void OpenRef(LocationRef location)
    {
        try { NewTab(location.Folder, location.Resolve(dock)); }
        catch (IOException ex) { Active.Status.Text = ex.Message; }
    }
    void Reopen() { if (closed.TryPop(out var item)) OpenRef(item); }
    void Bookmark(FileView pane)
    {
        var item = LocationRef.From(pane);
        var saved = dock.Library.Bookmarks;
        if (saved.RemoveAll(x => x.Same(item)) == 0)
        {
            saved.Add(item);
            pane.Status.Text = "Bookmark added to Workspace";
        }
        else pane.Status.Text = "Bookmark removed";
        dock.SaveLibrary();
    }
    internal void SaveTabs()
    {
        dock.Library.Saved = new(left.Tabs.Keys.Select(LocationRef.From).ToArray(),
            right?.Tabs.Keys.Select(LocationRef.From).ToArray() ?? []);
        dock.SaveLibrary();
        Active.Status.Text = "Workspace saved";
    }
    FileWorkspace? unavailable;
    void DismissUnavailable(object sender, RoutedEventArgs e)
    {
        unavailable = null;
        Unavailable.Visibility = Visibility.Collapsed;
    }
    void RetryUnavailable(object sender, RoutedEventArgs e)
    {
        if (unavailable != null) RestoreTabs(unavailable);
    }
    internal void RestoreTabs(FileWorkspace snapshot)
    {
        // Restore alongside current work. Never interpret an offline PC path locally.
        var missingLeft = new List<LocationRef>();
        var missingRight = new List<LocationRef>();
        void Restore(Group group, LocationRef[] locations)
        {
            foreach (var location in locations)
            {
                try
                {
                    var peer = location.Resolve(dock);
                    AddPane(group).Navigate(location.Folder, peer);
                }
                catch (IOException) { (group == left ? missingLeft : missingRight).Add(location); }
            }
        }
        Restore(left, snapshot.Left);
        if (snapshot.Right.Length > 0)
        {
            if (right == null)
            {
                RightWidth.Width = new(1, GridUnitType.Star);
                Divider.Visibility = Visibility.Visible;
                right = CreateGroup(2);
            }
            Restore(right, snapshot.Right);
            if (right.Tabs.Count == 0) CollapseSplit();
        }
        unavailable = missingLeft.Count + missingRight.Count == 0 ? null : new(missingLeft.ToArray(), missingRight.ToArray());
        Unavailable.Visibility = unavailable == null ? Visibility.Collapsed : Visibility.Visible;
        UnavailableText.ToolTip = UnavailableText.Text = "Unavailable locations · " +
            string.Join(", ", missingLeft.Concat(missingRight).Select(item => item.Name));
    }
    void WorkspaceMenu(object sender, RoutedEventArgs e)
    {
        var menu = DockWindow.FileMenu((Button)sender);
        WorkspaceCommands((label, action) => DockWindow.Add(menu, label, action), () => menu.Items.Add(new Separator()));
        dock.ShowDockMenu(menu, "Workspace");
    }
    void WorkspaceCommands(Action<string, Action> Add, Action separate)
    {
        if (right != null) Add("Compare visible folders", () =>
        {
            if (right == null) return;
            left.Current.Compare(right.Current);
            right.Current.Compare(left.Current);
        });
        Add("Transfer centre", dock.ShowTransfers);
        Add("Save current tabs and split", SaveTabs);
        if (dock.Library.Saved != null) Add("Open saved workspace", () => RestoreTabs(dock.Library.Saved));
        if (closed.Count > 0) Add("Reopen closed tab    Ctrl+Shift+T", Reopen);
        Add(dock.Library.Bookmarks.Any(b => b.Same(LocationRef.From(Active))) ? "Remove bookmark" : "Bookmark folder    Ctrl+D", () => Bookmark(Active));
        if (dock.Library.Bookmarks.Count > 0) separate();
        foreach (var item in dock.Library.Bookmarks) Add("★  " + item.Name, () => OpenRef(item));
        separate();
        Add("This PC", () => Active.Navigate(""));
        Add("Desktop", () => Active.Navigate(null));
        foreach (var peer in dock.Peers) Add(peer.Name, () => Active.Navigate("", peer));
        separate();
        foreach (var item in dock.Library.Recent) Add("Recent  ·  " + item.Name, () => OpenRef(item));
    }
}
