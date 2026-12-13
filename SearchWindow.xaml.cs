using System.Data;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ResDock;

internal sealed record SearchResult(string Glyph, string Name, string Detail, string Kind, Action Open, Action? Reveal = null);

internal partial class SearchWindow : Window
{
    readonly DockWindow dock;
    readonly Components services;
    readonly Task<FilesLibrary> library = Task.Run(() => FilesLibrary.Load());
    CancellationTokenSource? searching;
    readonly System.Windows.Threading.DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    long lastCheck;
    int indexVersion;
    internal void RefreshLive(long now)
    {
        if (!IsVisible || searching != null || Input.Text.Trim().Length < 2) return;
        bool remote = new SmartSearch(Input.Text).Machine != null;
        if (remote ? now - lastCheck >= 15000 : indexVersion != dock.Index.Revision)
            RunSearch(true);
    }
    internal SearchWindow(DockWindow dock, Components services)
    {
        InitializeComponent();
        this.dock = dock;
        this.services = services;
        refresh.Tick += (_, _) => RefreshLive(Environment.TickCount64);
        Loaded += (_, _) => { Input.Focus(); Search(); refresh.Start(); };
        Deactivated += (_, _) => { if (IsVisible) Close(); };
        Closed += (_, _) => { refresh.Stop(); searching?.Cancel(); services.PeersChanged -= Search; };
        services.PeersChanged += Search;
    }

    internal static string? Calculate(string text)
    {
        if (text.Length is 0 or > 100 || !Regex.IsMatch(text, @"^[\d.+*/%()\s-]+$") || !text.Any(char.IsDigit)) return null;
        try { return new DataTable().Compute(text, "")?.ToString(); }
        catch (Exception) { return null; }
    }

    void Change(object sender, TextChangedEventArgs e) { if (IsLoaded) Search(); }
    internal void Search() => RunSearch(false);
    async void RunSearch(bool background)
    {
        indexVersion = dock.Index.Revision;
        lastCheck = Environment.TickCount64;
        searching?.Cancel();
        using var current = searching = new CancellationTokenSource();
        var ct = current.Token;
        string text = Input.Text.Trim();
        var query = new SmartSearch(text);
        var results = new List<SearchResult>();
        Hint.Visibility = Input.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        Pin.Visibility = !query.Content && services.Enabled.DesktopOverlay && text.Length > 0 && query.Machine != "*" ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = "↑ ↓  Select     Enter  Open     Ctrl+Enter  Show folder     Esc  Close     pc:*  All paired PCs";
        if (query.Content && (!dock.Index.ContentEnabled || query.Machine != null))
        {
            Results.ItemsSource = null;
            Status.Text = "Content search is local only. Enable text indexing in Dock settings and omit pc: filters.";
            searching = null;
            return;
        }
        int failed = 0, pending = 0;
        void Render()
        {
            if (ct.IsCancellationRequested || !IsVisible || background) return;
            var selected = Results.SelectedItem as SearchResult;
            Results.ItemsSource = results.OrderBy(r => query.Score(r.Name)).Take(150).ToArray();
            var retained = selected == null ? null : Results.Items.Cast<SearchResult>().FirstOrDefault(r =>
                r.Kind == selected.Kind && r.Name == selected.Name && r.Detail == selected.Detail);
            if (retained != null) Results.SelectedItem = retained;
            else Results.SelectedIndex = 0;
            if (text != "") Status.Text = $"{Results.Items.Count} results" + (pending > 0 ? $"   ·   Searching {pending} locations…" : "") +
                (failed > 0 ? $"   ·   {failed} unavailable" : "") + "   ·   Ctrl+Enter  Show folder    ·    Esc  Close";
        }
        async Task Files(Peer? peer)
        {
            try
            {
                var entries = peer == null ? await dock.SearchFiles(text, ct) : await services.SearchPeer(peer, text, ct);
                if (ct.IsCancellationRequested) return;
                foreach (var f in entries)
                {
                    var device = peer?.Name ?? "This PC";
                    results.Add(new(f.Folder ? "\uE8B7" : "\uE8A5", f.Name, f.FullPath,
                        peer != null && !f.Folder ? "Download · " + device : device,
                        () => services.OpenResult(peer, f), () => services.OpenFolder(peer, Path.GetDirectoryName(f.FullPath) ?? "")));
                }
            }
            catch (Exception) { failed++; }
            finally { pending--; Render(); }
        }
        try
        {
            if (query.Machine == null)
            {
                if (Calculate(text) is string number)
                    results.Add(new("\uE8EF", number, text, "Copy answer", () => Clipboard.SetText(number)));
                results.AddRange(dock.ImmediateResults(text));
            }
            Render();
            if (query.Machine == null && !query.Content && (services.Enabled.DesktopOverlay || services.Enabled.LanSharing))
            {
                var saved = await library;
                if (ct.IsCancellationRequested) return;
                foreach (var location in saved.Recent.Where(item => item.Folder?.Length > 0 &&
                    (item.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || item.Folder.Contains(text, StringComparison.OrdinalIgnoreCase))))
                {
                    var peer = location.DeviceId == null ? null : services.Matching("*").FirstOrDefault(p => p.Id == location.DeviceId);
                    if (peer == null && location.DeviceId != null) continue;
                    results.Add(new("\uE823", location.Name, location.Folder!, "Recent · " + (peer?.Name ?? "This PC"),
                        () => services.OpenFolder(peer, location.Folder!)));
                }
                Render();
            }
            if (text.Length < 2) return;
            await Task.Delay(220, ct);
            if (query.Machine == null)
            {
                var apps = await Task.Run(() => dock.Index.Apps(ct), ct);
                if (ct.IsCancellationRequested) return;
                foreach (string app in apps.Where(a => Pins.Label(a).Contains(text, StringComparison.OrdinalIgnoreCase)).Take(25))
                    results.Add(new("\uE71D", Pins.Label(app), app, "Application", () => DockWindow.Launch(app)));
            }
            var locations = services.Matching(query.Machine).Cast<Peer?>().ToList();
            if (query.Machine == null || query.Machine == "*") locations.Insert(0, null);
            pending = locations.Count;
            Render();
            await Task.WhenAll(locations.Select(Files));
            if (background) { background = false; Render(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Status.Text = ex.Message; }
        finally { if (searching == current) searching = null; }
    }

    void Save(object sender, RoutedEventArgs e)
    {
        var query = new SmartSearch(Input.Text);
        var peers = services.Matching(query.Machine).ToArray();
        if (query.Machine != null && peers.Length != 1) { Status.Text = "Choose one paired PC using pc:NAME"; return; }
        services.SaveQuery(Input.Text.Trim(), peers.FirstOrDefault());
        Close();
    }

    void Execute(bool reveal)
    {
        if (Results.SelectedItem is not SearchResult item) return;
        Close();
        try { (reveal ? item.Reveal ?? item.Open : item.Open)(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "ResDock search"); }
    }
    void Open(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject o && ItemsControl.ContainerFromElement(Results, o) is ListBoxItem) Execute(false);
    }
    void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Enter) Execute(Keyboard.Modifiers == ModifierKeys.Control);
        else if (e.Key is Key.Up or Key.Down && Results.Items.Count > 0)
        {
            Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, Results.Items.Count - 1);
            Results.ScrollIntoView(Results.SelectedItem);
        }
        else return;
        e.Handled = true;
    }
}
