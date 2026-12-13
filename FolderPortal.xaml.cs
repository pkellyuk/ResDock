using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ResDock;

internal sealed record PortalLayout(string Folder, string? DeviceId, string DeviceName, double X, double Y,
    double Width = 360, double Height = 320, string? Query = null);

internal partial class FolderPortal : UserControl
{
    internal PortalLayout Layout { get; private set; }
    readonly FileSession dock;
    readonly ThisPcIcon board;
    readonly DispatcherTimer refresh = new();
    FileSystemWatcher? watcher;
    CancellationTokenSource? loading;
    Peer? peer;
    FileView.Row? pressed;
    Point origin;
    bool busy;
    internal FolderPortal(ThisPcIcon board, FileSession dock, PortalLayout layout)
    {
        InitializeComponent();
        this.board = board;
        this.dock = dock;
        Layout = layout;
        Heading.Text = Path.GetFileName(layout.Folder.TrimEnd('\\'));
        if (Heading.Text.Length == 0) Heading.Text = layout.Folder;
        if (layout.Query != null) Heading.Text = "Search · " + layout.Query;
        MoveGrip.ToolTip = layout.Query ?? layout.Folder;
        MoveGrip.DragDelta += (_, e) => Place(Layout with { X = Layout.X + e.HorizontalChange, Y = Layout.Y + e.VerticalChange });
        ResizeGrip.DragDelta += (_, e) => Place(Layout with { Width = Layout.Width + e.HorizontalChange, Height = Layout.Height + e.VerticalChange });
        MoveGrip.DragCompleted += (_, e) =>
        {
            if (!e.Canceled && dock.AtPointer() is { } other && other != board) other.MovePortalHere(this, board);
            else board.SavePortals();
        };
        ResizeGrip.DragCompleted += (_, _) => board.SavePortals();
        Place(layout);
        refresh.Tick += (_, _) => { refresh.Stop(); if (IsVisible && !busy) Refresh(); else Schedule(); };
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => { refresh.Stop(); loading?.Cancel(); watcher?.Dispose(); watcher = null; };
        Entries.PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        DragLeave += (_, _) => Frame.SetResourceReference(Border.BorderBrushProperty, "DockRim");
    }

    internal void Place(PortalLayout item)
    {
        Width = Math.Min(board.Width, Math.Max(270, item.Width));
        Height = Math.Min(board.Height, Math.Max(180, item.Height));
        var x = Math.Clamp(item.X, 0, board.Width - Width);
        var y = Math.Clamp(item.Y, 0, board.Height - Height);
        Canvas.SetLeft(this, x);
        Canvas.SetTop(this, y);
        Layout = item with { X = x, Y = y, Width = Width, Height = Height };
    }

    void Schedule(int ms = 15000)
    {
        refresh.Stop();
        if (!IsLoaded) return;
        refresh.Interval = TimeSpan.FromMilliseconds(ms);
        refresh.Start();
    }

    void Watch()
    {
        if (watcher != null || Layout.DeviceId != null || Layout.Query != null) return;
        void Changed(object sender, FileSystemEventArgs e) => Dispatcher.InvokeAsync(() => Schedule(350));
        watcher = new FileSystemWatcher(Layout.Folder);
        watcher.Created += Changed;
        watcher.Deleted += Changed;
        watcher.Renamed += Changed;
        watcher.Changed += Changed;
        watcher.EnableRaisingEvents = true;
    }

    internal async void Refresh()
    {
        if (!IsLoaded) return;
        refresh.Stop();
        loading?.Cancel();
        using var current = loading = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        peer = dock.Peers.FirstOrDefault(p => p.Id == Layout.DeviceId);
        Device.Text = peer?.Name ?? Layout.DeviceName;
        try
        {
            if (Layout.DeviceId != null && peer == null) throw new IOException("PC unavailable or unpaired");
            if (Entries.Items.Count == 0) Status.Text = "Loading…";
            var files = (await dock.Request(peer, new(Layout.Query == null ? "list" : "search", Layout.Folder, Layout.Query), current.Token)).Items!;
            if (current != loading || !IsLoaded) return;
            var rows = files.Take(500).Select(f => new FileView.Row(f, null)).ToArray();
            if (!Entries.Items.Cast<FileView.Row>().SequenceEqual(rows)) Entries.ItemsSource = rows;
            Status.Text = files.Length > 500 ? $"Showing 500 of {files.Length}  ·  Open in Files for all" : $"{files.Length} items";
            Watch();
        }
        catch (Exception ex)
        {
            if (current != loading || !IsLoaded) return;
            Entries.ItemsSource = null;
            Status.Text = Layout.DeviceId == null ? ex.Message : "Offline or unavailable  ·  Retry with Refresh";
            Status.ToolTip = ex.Message;
            watcher?.Dispose();
            watcher = null;
        }
        finally
        {
            if (loading == current) { loading = null; Schedule(watcher == null ? 15000 : 60000); }
        }
    }

    bool Available => Layout.DeviceId == null || peer != null;
    void Remove(object sender, RoutedEventArgs e) => board.RemovePortal(this);
    void Reload(object sender, RoutedEventArgs e) => Refresh();
    void OpenFolder(object sender, RoutedEventArgs e) { if (Available) dock.Browse(Layout.Folder, peer); }
    FileView.Row? Hit(object source) => source is DependencyObject o &&
        ItemsControl.ContainerFromElement(Entries, o) is ListBoxItem { DataContext: FileView.Row row } ? row : null;
    void OpenItem(object sender, MouseButtonEventArgs e)
    {
        if (Hit(e.OriginalSource) is { } row) Open(row);
    }
    void Open(FileView.Row row)
    {
        if (!Available) return;
        if (row.File.Folder) dock.Browse(row.File.FullPath, peer);
        else if (peer != null) dock.CopyFiles(peer, [row.File.FullPath], null, null);
        else if (FileView.FolderTarget(row.File.FullPath) is string folder) dock.Browse(folder);
        else DockWindow.Launch(row.File.FullPath);
    }
    void ItemMenu(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var menu = DockWindow.FileMenu(Entries);
        var row = Hit(e.OriginalSource);
        if (row != null)
        {
            DockWindow.Add(menu, peer != null && !row.File.Folder ? "Download" : "Open", () => Open(row));
            if (row.File.Folder) DockWindow.Add(menu, "Add folder portal", () =>
            {
                if (Available) board.AddPortal(row.File.FullPath, peer);
            });
            if (Layout.DeviceId == null) DockWindow.Add(menu, "Add desktop shortcut", () => board.AddShortcut(row.File.FullPath));
        }
        DockWindow.Add(menu, "Refresh", Refresh);
        DockWindow.Add(menu, "Remove portal", () => board.RemovePortal(this));
        dock.ShowDockMenu(menu, row?.Name ?? Heading.Text);
    }
    void Press(object sender, MouseButtonEventArgs e)
    {
        origin = Desktop.Pointer();
        pressed = e.ClickCount == 1 ? Hit(e.OriginalSource) : null;
    }
    void MoveItem(object sender, MouseEventArgs e)
    {
        if (busy || pressed is not { } row || !Shell.LeftDown || e.LeftButton != MouseButtonState.Pressed ||
            (Desktop.Pointer() - origin).Length < SystemParameters.MinimumHorizontalDragDistance) return;
        pressed = null;
        Dispatcher.InvokeAsync(() =>
        {
            if (busy || !IsLoaded || !Shell.LeftDown || !Available || !Entries.Items.Contains(row)) return;
            if (Entries.IsMouseCaptureWithin) Mouse.Capture(null);
            busy = true;
            var id = Guid.NewGuid();
            var device = peer;
            try
            {
                string[] paths = [row.File.FullPath];
                if (device != null) dock.StartRemoteDrag(id, device, paths);
                using var guard = new FileDragGuard(new WindowInteropHelper(board).Handle);
                DragDrop.DoDragDrop(Entries, FileView.SelectionData(id, device, paths), DragDropEffects.Copy);
            }
            catch (Exception ex) { Status.Text = ex.Message; }
            finally { if (device != null) dock.EndRemoteDrag(id); busy = false; }
        }, DispatcherPriority.Input);
    }

    internal void CopyInto(string[] paths)
    {
        if (Layout.Query == null && Available && paths.Length > 0) dock.CopyFiles(null, paths, peer, Layout.Folder);
    }

    void Hover(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = Layout.Query == null && Available && (e.Data.GetDataPresent(DataFormats.FileDrop) || FileView.HasSelection(e.Data))
            ? e.AllowedEffects & DragDropEffects.Copy : DragDropEffects.None;
        Frame.SetResourceReference(Border.BorderBrushProperty, e.Effects == DragDropEffects.None ? "DockRim" : "DockAccent");
    }
    void Dropped(object sender, DragEventArgs e)
    {
        Hover(sender, e);
        Frame.SetResourceReference(Border.BorderBrushProperty, "DockRim");
        if (e.Effects == DragDropEffects.None) return;
        string folder = Hit(e.OriginalSource) is { File.Folder: true } row ? row.File.FullPath : Layout.Folder;
        try
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) dock.CopyFiles(null, paths, peer, folder);
            else dock.DropRemote(FileView.SelectionId(e.Data), peer, folder);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
