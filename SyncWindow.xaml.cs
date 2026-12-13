using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace ResDock;

internal partial class SyncWindow : Window
{
    readonly FileSession dock;
    readonly LanService service;
    readonly Peer peer;
    FolderSync? model;
    CancellationTokenSource? active;
    internal SyncWindow(FileSession dock, LanService service, Peer peer)
    {
        InitializeComponent();
        this.dock = dock;
        this.service = service;
        this.peer = peer;
        Heading.Text = "Folder sync   ·   " + peer.Name;
        Identity.Text = peer.ShortId;
        Saved.Items.Add("New folder pair");
        foreach (var pair in FolderSync.Saved(dock.SyncRoot, peer.Id))
            Saved.Items.Add(new ComboBoxItem { Content = $"{pair.LocalRoot}    {(pair.BothWays ? "↔" : "→")}    {pair.RemoteRoot}", Tag = pair });
        Saved.SelectedIndex = 0;
        Closed += (_, _) => active?.Cancel();
    }
    void Choose(object sender, SelectionChangedEventArgs args)
    {
        var pair = (Saved.SelectedItem as ComboBoxItem)?.Tag as SyncPair;
        Source.Text = pair?.LocalRoot ?? "";
        Target.Text = pair?.RemoteRoot ?? "";
        Both.IsChecked = pair?.BothWays == true;
        Reset(sender, args);
    }
    void Local(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) == true) Source.Text = picker.FolderName;
    }
    async void Remote(object sender, RoutedEventArgs e)
    {
        try
        {
            var location = Target.Text.Trim();
            var listing = await dock.Files.Request(peer, new("list", location));
            var menu = DockWindow.FileMenu((Button)sender);
            if (location.Length > 0) DockWindow.Add(menu, "Up one level", () => Target.Text = Path.GetDirectoryName(location) ?? "");
            foreach (var entry in listing.Items!.Where(f => f.Folder))
                DockWindow.Add(menu, entry.Name, () => Target.Text = entry.FullPath);
            if (menu.Items.Count > 0) dock.ShowDockMenu(menu, peer.Name);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    void Changed(object sender, TextChangedEventArgs e) => Reset(sender, e);
    void Reset(object sender, RoutedEventArgs e)
    {
        if (ApplyButton == null) return;
        ApplyButton.IsEnabled = HistoryButton.IsEnabled = false;
        Changes.ItemsSource = null;
        model = null;
    }
    void Stop(object sender, RoutedEventArgs e) => active?.Cancel();
    void Preview(object sender, RoutedEventArgs e) => Execute(false);
    void Apply(object sender, RoutedEventArgs e) => Execute(true);
    void Restore(object sender, RoutedEventArgs e)
    {
        if (Changes.SelectedItem is not SyncChange change || model == null)
        { Status.Text = "Select a deleted item in the preview first."; return; }
        try
        {
            model.RestoreMissing(change);
            Changes.ItemsSource = model.Changes.ToArray();
            Status.Text = "Restore added to preview. Review changes, then choose Apply and save.";
        }
        catch (IOException ex) { Status.Text = ex.Message; }
    }
    void History(object sender, RoutedEventArgs e)
    {
        Changes.ItemsSource = model?.History.Reverse().ToArray();
        ApplyButton.IsEnabled = false;
        Status.Text = "Run Preview changes to return to the current plan.";
    }
    async void Execute(bool apply)
    {
        if (active != null) return;
        using var token = active = new CancellationTokenSource();
        Options.IsEnabled = PreviewButton.IsEnabled = ApplyButton.IsEnabled = HistoryButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        try
        {
            if (!service.Trusted(peer)) throw new IOException("Pairing was revoked.");
            if (!apply)
            {
                Status.Text = "Comparing content on both computers…";
                var pair = new SyncPair(peer.Id, Path.TrimEndingDirectorySeparator(Source.Text.Trim()),
                    Path.TrimEndingDirectorySeparator(Target.Text.Trim()), Both.IsChecked == true);
                model = new FolderSync(dock.Files, peer, pair, dock.SyncRoot);
                await Task.Run(() => model.Preview(token.Token));
                ApplyButton.IsEnabled = true;
            }
            else if (model != null)
            {
                await model.Apply(dock.QueueSync, token.Token, text => Status.Text = text);
            }
            if (model == null) return;
            HistoryButton.IsEnabled = true;
            Changes.ItemsSource = model.Changes.ToArray();
            int count = model.Changes.Count(c => c.Action is "Send" or "Receive");
            Status.Text = (apply ? "Saved. " : "") + $"{count} changes to apply   ·   {model.Changes.Count - count} kept for review";
        }
        catch (OperationCanceledException) { Status.Text = "Stopped. Check Transfers for any job already queued."; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            active = null;
            StopButton.IsEnabled = false;
            Options.IsEnabled = PreviewButton.IsEnabled = true;
        }
    }
}

internal sealed partial class FileSession
{
    internal string SyncRoot => Path.Combine(testRoot ?? Maintenance.Root, "sync");
    internal Task QueueSync(TransferPlan plan) => Center.QueueSync(plan);
}
