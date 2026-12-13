using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ResDock;

internal sealed record ShelfEntry(Peer? Source, string Path)
{
    public override string ToString() => $"{Source?.Name ?? "This PC"}   ·   {System.IO.Path.GetFileName(Path)}";
}

internal partial class NearbyWindow
{
    bool refreshing;
    string? current;
    long nextCheck;
    Peer? Selected => Known.SelectedItem as Peer;

    async void UpdatePeer()
    {
        if (current != Selected?.Id) ShowSearch(false);
        Features.IsEnabled = Selected != null;
        if (Selected is not Peer peer)
        {
            current = null;
            PeerName.Text = "Select a paired PC";
            PeerDescription.Text = "";
            ClipSharing.IsChecked = Auto.IsChecked = Handoff.IsChecked = false;
            return;
        }
        var links = service.Connections;
        var policy = links.Options(peer.Id);
        ClipSharing.IsChecked = Auto.IsEnabled = policy.Clipboard;
        Auto.IsChecked = policy.Automatic;
        Handoff.IsChecked = policy.Handoff;
        ReceiveButton.IsEnabled = links.Latest(peer.Id, "clipboard") != null;
        ReceiveFolder.IsEnabled = links.Latest(peer.Id, "handoff") != null;
        if (current == peer.Id && Environment.TickCount64 < nextCheck) return;
        current = peer.Id;
        nextCheck = Environment.TickCount64 + 20000;
        PeerName.Text = peer.Name;
        PeerDescription.Text = peer.ShortId + "   ·   Checking connection…";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var reply = await service.Call(peer, new("storage", ""), null, timeout.Token);
            if (current != peer.Id) return;
            PeerDescription.Text = "Online   ·   " + peer.ShortId + "\n" +
                string.Join("    ", reply.Items!.Select(f => $"{f.Name} {TransferRow.Size(f.Length)} free"));
        }
        catch (Exception ex)
        {
            if (current == peer.Id) PeerDescription.Text = peer.ShortId + (Transfers.LegacyProbe(ex) ?
                "   ·   Online, older version" : "   ·   Offline or unavailable");
        }
    }

    CancellationTokenSource? lookup;
    void ShowSearch(bool searching)
    {
        lookup?.Cancel();
        Found.Visibility = PairButton.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        Matches.Visibility = OpenItem.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        PinFolder.Visibility = searching && dock.HasDesktop ? Visibility.Visible : Visibility.Collapsed;
        Matches.ItemsSource = null;
    }
    void Discover(object sender, RoutedEventArgs e) { ShowSearch(false); Status.Text = "Looking for nearby PCs…"; }
    void Favorites(object sender, RoutedEventArgs e)
    {
        if (Selected is not Peer peer) { Status.Text = "Select a paired PC first."; return; }
        ShowSearch(true);
        Matches.ItemsSource = FilesLibrary.Load().Bookmarks.Where(b => b.DeviceId == peer.Id && b.Folder?.Length > 0)
            .Select(b => new FileEntry(b.Folder!, true, 0, 0)).ToArray();
        Status.Text = $"Favourites on {peer.Name}   ·   Use Ctrl+D in Files to add a folder";
    }
    void QueryKeys(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Find(sender, e); }
    }
    void MatchKeys(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space) { e.Handled = true; OpenMatch(sender, e); }
    }
    internal async void Find(object sender, RoutedEventArgs e)
    {
        if (Selected is not Peer peer) { Status.Text = "Select a paired PC first."; return; }
        string query = Keywords.Text.Trim();
        if (query.Length is 0 or > 350 || new SmartSearch(query) is { Content: true } or { Machine: not null })
        { Status.Text = "Enter a file name or filter for the selected PC."; return; }
        ShowSearch(true);
        using var token = lookup = new CancellationTokenSource();
        Status.Text = "Searching " + peer.Name + "…";
        try
        {
            var reply = await service.Call(peer, new("search", "", query), null, token.Token);
            if (token.IsCancellationRequested || Selected?.Id != peer.Id) return;
            Matches.ItemsSource = reply.Items;
            Status.Text = $"{Matches.Items.Count} results on {peer.Name}";
        }
        catch (Exception ex) { if (!token.IsCancellationRequested) Status.Text = ex.Message; }
        finally { if (lookup == token) lookup = null; }
    }
    void PinMatch(object sender, RoutedEventArgs e)
    {
        if (Selected is Peer peer && Matches.SelectedItem is FileEntry { Folder: true } folder)
            dock.PinPortal(folder.FullPath, peer);
        else Status.Text = "Choose a folder first.";
    }
    void OpenMatch(object sender, RoutedEventArgs e)
    {
        if (Selected is Peer peer && Matches.SelectedItem is FileEntry item) Inspect(peer, item);
    }
    void Inspect(Peer peer, FileEntry item)
    {
        if (item.Folder) { dock.Browse(item.FullPath, peer); return; }
        var row = new FileView.Row(item, null);
        new QuickLook(dock, peer, [row], row, _ => { }) { Owner = this }.Show();
    }

    void Permission(object sender, RoutedEventArgs e)
    {
        if (Selected is not Peer peer) return;
        try
        {
            service.Connections.Configure(peer.Id, new(ClipSharing.IsChecked == true, Auto.IsChecked == true, Handoff.IsChecked == true));
            Status.Text = "Connection preferences saved for " + peer.Name;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        UpdatePeer();
    }

    async void SendText(object sender, RoutedEventArgs e)
    {
        if (Selected is not Peer peer) return;
        try
        {
            if (!service.Connections.Options(peer.Id).Clipboard) throw new IOException("Enable text sharing on both PCs first.");
            await service.Call(peer, Connections.Packet("clipboard", ClipboardBridge.ReadText()), null, default);
            Status.Text = "Text sent to the ResDock inbox on " + peer.Name;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    void GetText(object sender, RoutedEventArgs e)
    {
        if (Selected is not Peer peer || service.Connections.Latest(peer.Id, "clipboard") is not { } text) return;
        try { dock.ClipboardSync?.Apply(text.Text); Status.Text = "Copied text from " + peer.Name; }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    async void GiveFolder(object sender, RoutedEventArgs e)
    {
        if (Selected is not Peer peer) return;
        try
        {
            if (!service.Connections.Options(peer.Id).Handoff) throw new IOException("Enable handoff on both PCs first.");
            var picker = new OpenFolderDialog();
            if (picker.ShowDialog(this) != true) return;
            await service.Call(peer, Connections.Packet("handoff", FileHost.Local(picker.FolderName)), null, default);
            Status.Text = "Open the handoff on " + peer.Name + " within 2 minutes.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    async void GiveFile(object sender, RoutedEventArgs e)
    {
        if (Selected is not Peer peer) return;
        try
        {
            if (!service.Connections.Options(peer.Id).Handoff) throw new IOException("Enable handoff on both PCs first.");
            var picker = new OpenFileDialog();
            if (picker.ShowDialog(this) != true) return;
            await service.Call(peer, Connections.Packet("handoff", FileHost.Local(picker.FileName)), null, default);
            Status.Text = "Preview the file on " + peer.Name + " within 2 minutes.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    async void GetFolder(object sender, RoutedEventArgs e)
    {
        if (Selected is not Peer peer || service.Connections.Latest(peer.Id, "handoff") is not { } folder) return;
        try
        {
            var info = await service.Call(peer, new("info", folder.Text), null, default);
            if (Selected?.Id == peer.Id && service.Connections.Latest(peer.Id, "handoff") == folder)
                Inspect(peer, info.Items!.Single());
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    internal void AddShelf(Peer? source, string[] paths)
    {
        foreach (var path in paths)
        {
            if (Shelf.Items.OfType<ShelfEntry>().Any(f => f.Source?.Id == source?.Id &&
                string.Equals(path, f.Path, StringComparison.OrdinalIgnoreCase))) continue;
            Shelf.Items.Add(new ShelfEntry(source, path));
        }
        Status.Text = $"{Shelf.Items.Count} items on the shelf. Select a PC and choose Send shelf.";
    }
    void RemoveShelf(object sender, RoutedEventArgs e)
    {
        foreach (var item in Shelf.SelectedItems.Cast<ShelfEntry>().ToArray()) Shelf.Items.Remove(item);
    }
    void SendShelf(object sender, RoutedEventArgs e)
    {
        if (Selected is not Peer peer) { Status.Text = "Choose a paired PC first."; return; }
        foreach (var batch in Shelf.Items.OfType<ShelfEntry>().GroupBy(x => x.Source?.Id))
        {
            try { dock.CopyFiles(dock.Resolve(batch.Key), batch.Select(f => f.Path).ToArray(), peer, null); }
            catch (Exception ex) { Status.Text = ex.Message; }
        }
    }
    void History(object sender, RoutedEventArgs e) => dock.ShowTransfers();
    void SyncFolders(object sender, RoutedEventArgs e)
    {
        if (Selected != null) new SyncWindow(dock, service, Selected) { Owner = this }.Show();
    }
}
