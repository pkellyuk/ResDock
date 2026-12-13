using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ResDock;

internal partial class NearbyWindow : Window
{
    readonly FileSession dock;
    readonly LanService service;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    string[] pending = [];
    internal NearbyWindow(FileSession dock, LanService service)
    {
        InitializeComponent();
        this.dock = dock;
        this.service = service;
        Identity.Text = $"This PC   ·   {service.Self.Name}   ·   {service.Self.ShortId}";
        Refresh();
        Known.SelectionChanged += (_, _) => { if (!refreshing) UpdatePeer(); };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Closed += (_, _) => { timer.Stop(); lookup?.Cancel(); };
    }
    void Refresh()
    {
        void Fill(ListBox list, IEnumerable<Peer> peers)
        {
            var before = list.SelectedItem as Peer;
            var items = peers.OrderBy(p => p.Name).ToArray();
            list.ItemsSource = items;
            list.SelectedItem = items.FirstOrDefault(p => p.Id == before?.Id);
        }
        refreshing = true;
        Fill(Found, service.Visible);
        Fill(Known, service.Paired);
        refreshing = false;
        UpdatePeer();
    }
    void Pair(object sender, RoutedEventArgs e)
    {
        if (Found.SelectedItem is not Peer peer) { Status.Text = "Select a nearby PC first."; return; }
        var code = service.Match(peer);
        string display = string.Join("  ", Enumerable.Range(0, 5).Select(i => code.Substring(i * 4, 4)));
        if (MessageBox.Show(this, $"Pair with {peer.Name}?\n\n{display}\n\nConfirm only if the code matches on both screens. This grants read, write and delete access to all local drives your account can access, without further prompts.", "Compare pairing codes", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes) Trust(peer, true);
    }
    void Trust(Peer p, bool value)
    {
        try
        {
            service.Pair(p, value);
            dock.RefreshDevices();
            Refresh();
            if (value) Known.SelectedItem = service.Paired.FirstOrDefault(x => x.Id == p.Id);
            Status.Text = value ? "Confirm on the other PC too, then select Browse drives." : "This PC has revoked access.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    void Unpair(object sender, RoutedEventArgs e)
    {
        if (Known.SelectedItem is Peer peer) Trust(peer, false);
    }
    void Browse(object sender, RoutedEventArgs e)
    {
        if (Known.SelectedItem is Peer peer) dock.Browse("", peer);
        else Status.Text = "Select a paired PC.";
    }
    void Choose(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Multiselect = true };
        if (picker.ShowDialog(this) == true) SelectFiles(picker.FileNames);
    }
    internal void SelectFiles(string[] paths)
    {
        pending = paths;
        Status.Text = $"{paths.Length} selected. Choose a paired PC and press Send.";
    }
    void Dropped(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        SelectFiles(paths);
        if (Known.SelectedItem != null) Send(sender, e);
    }
    void Send(object sender, RoutedEventArgs e)
    {
        if (Known.SelectedItem is not Peer peer || pending.Length == 0) { Status.Text = "Select a paired PC and files."; return; }
        dock.CopyFiles(null, pending, peer, null);
        pending = [];
        Status.Text = "See Transfers for progress.";
    }
}
