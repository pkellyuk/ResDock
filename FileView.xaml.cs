using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace ResDock;

internal partial class FileView : UserControl, IDisposable
{
    internal record Row(FileEntry File, ImageSource? Icon, bool Alias = false, FileLabel? Label = null)
    {
        public string Name => File.Name;
        public string Marker => Label?.Color ?? "Transparent";
        public string When => File.Modified <= 0 ? "" : new DateTime(File.Modified, DateTimeKind.Utc).ToLocalTime().ToString("g");
        public bool Shortcut => Alias || Extension is "LNK" or "URL";
        public string Kind => Icon != null ? "Native" : !File.Folder ? "File" :
            Path.GetPathRoot(File.FullPath) == File.FullPath ? "Drive" : "Folder";
        public string Detail => Label?.Tag ?? Description;
        public string Description => Kind == "Drive" ? "Local drive" : Shortcut ? "Shortcut" : File.Detail;
        public string Extension => Path.GetExtension(Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 and <= 5 } ext ? ext : "FILE";
        public string Tint => Extension switch
        {
            "PDF" or "PPT" or "PPTX" => "#C64147",
            "XLS" or "XLSX" or "CSV" => "#08785B",
            "JPG" or "JPEG" or "GIF" or "PNG" or "SVG" => "#8153C9",
            "ZIP" or "RAR" or "7Z" => "#99600B",
            "MP3" or "MP4" or "WAV" or "MKV" => "#B03A87",
            _ => "#265EB9"
        };
    }
    record Selection(Peer? Peer, string[] Paths);
    const string Format = "ResDock.FileSelection";
    static (Guid Id, Selection Value)? copied, dragged;
    readonly FileSession dock;
    string? path;
    Peer? peer;
    sealed record PressedFile(Row Row, Point ScreenPoint);
    PressedFile? pressed;
    bool dragQueued;
    int revision;
    CancellationTokenSource? listing;
    static string HomePath => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    internal bool Remote => peer != null;
    string Destination => path ?? HomePath;

    internal FileView(FileSession dock)
    {
        InitializeComponent();
        this.dock = dock;
        iconPanel = Items.ItemsPanel;
        iconTemplate = Items.ItemTemplate;
        spring.Tick += SpringTick;
        DragLeave += (_, _) => ClearDropHint();
        PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        Items.LostMouseCapture += (_, _) => pressed = null;
        Unloaded += (_, _) => { pressed = null; EndSpring(false); };
        SizeChanged += (_, _) =>
        {
            Sidebar.Visibility = ActualWidth < 730 ? Visibility.Collapsed : Visibility.Visible;
            SearchBox.Width = ActualWidth < 620 ? 105 : 156;
            Hint.Text = ActualWidth < 620 ? "Search" : "Search this folder";
            foreach (Button action in Actions.Children)
            {
                action.Padding = ActualWidth < 820 ? new Thickness(6,7,6,7) : new Thickness(10,8,10,8);
                action.Tag ??= action.Content;
                action.ToolTip ??= action.Tag;
                action.Content = ActualWidth < 510 ? null : action.Tag;
                System.Windows.Automation.AutomationProperties.SetName(action, (string)action.Tag!);
            }
            BuildTrail();
        };
        UpdatePlaces();
    }

    internal FileWindow Host { get; set; } = null!;
    internal string? Folder => path;
    internal Peer? Device => peer;
    public void Dispose()
    {
        revision++;
        EndSpring(true);
        preview?.Close();
        listing?.Cancel();
    }

    internal void UpdatePlaces()
    {
        if (!Tree.Items.OfType<TreeViewItem>().Skip(1).Select(t => t.Tag).SequenceEqual(dock.Peers.Select(p => (object)p.Id)) || Tree.Items.Count == 0)
            RebuildTree();
        NearbyButton.Visibility = dock.CanShare ? Visibility.Visible : Visibility.Collapsed;
        if (peer != null && !dock.Peers.Any(p => p.Id == peer.Id))
        {
            // An unavailable remote pane must never become a local drop target.
            revision++;
            listing?.Cancel();
            preview?.Close();
            ClearDropHint();
            EndSpring(true);
            Items.ItemsSource = null;
            Siblings.ItemsSource = null;
            Status.Text = $"{peer.Name} is unavailable. Reconnect or pair again, then press F5.";
        }
        Places.Children.Clear();
        PeerTitle.Visibility = dock.Peers.Any() ? Visibility.Visible : Visibility.Collapsed;
        foreach (var computer in dock.Peers)
        {
            var go = new Button { Uid = "\uE7F8", HorizontalContentAlignment = HorizontalAlignment.Left, Content = computer.Name, ToolTip = computer.ToString(), Tag = computer };
            go.AllowDrop = true;
            go.DragOver += (_, e) => { ClearHighlight(); DescribeDrop(e, computer); };
            go.Drop += (_, e) =>
            {
                e.Handled = true;
                e.Effects = DragDropEffects.Copy;
                EndSpring(false);
                try { if (Read(e.Data, dragged) is { } s) Transfer(s, null, computer); }
                catch (Exception ex) { Status.Text = ex.Message; }
            };
            go.Click += (_, _) => Navigate("", computer);
            Places.Children.Add(go);
        }
    }

    internal async void Navigate(string? folder, Peer? computer = null, bool remember = true)
    {
        pressed = null;
        preview?.Close();
        if (remember && revision > 0 && (path != folder || peer?.Id != computer?.Id))
            { history.Push((path, peer)); forward.Clear(); }
        ForwardButton.IsEnabled = forward.Count > 0;
        BackButton.IsEnabled = history.Count != 0;
        Query.Clear();
        HomeButton.SetResourceReference(BackgroundProperty, folder == null ? "DockSelected" : "FileClear");
        PcButton.SetResourceReference(BackgroundProperty, folder == "" && computer == null ? "DockSelected" : "FileClear");
        Heading.Text = folder == null ? "Desktop" : folder == "" ? computer?.Name ?? "This PC" :
            Path.GetFileName(folder) is { Length: > 0 } name ? name : folder;
        int version = ++revision;
        listing?.Cancel();
        using var current = listing = new CancellationTokenSource();
        var started = Environment.TickCount64;
        path = folder;
        peer = computer == null ? null : dock.Peers.FirstOrDefault(p => p.Id == computer.Id) ?? computer;
        computer = peer;
        Location.Text = folder == null ? "Desktop" : $"{computer?.Name ?? "This PC"}   {folder}";
        BuildTrail();
        Host.UpdateTab(this);
        Items.ItemsSource = null;
        Status.Text = "Loading…";
        try
        {
            FileEntry[] list;
            if (folder == null)
            {
                list = await Task.Run(() =>
                {
                    string shared = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                    return FileHost.List(HomePath).Concat(string.IsNullOrEmpty(shared) ? [] : FileHost.List(shared))
                        .OrderByDescending(f => f.Folder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                });
            }
            else list = (await dock.Request(computer, new("list", folder), current.Token)).Items!;
            if (version != revision) return;
            var rows = await Task.Run(() => list.Select((f, i) =>
                new Row(f, computer == null && i < 160 && !f.Folder && Pins.CanMeasure(f.FullPath) ? Desktop.Icon(f.FullPath) : null)).ToArray());
            if (version != revision) return;
            if (dock.Library.Labels.Count > 0)
                for (int i = 0; i < rows.Length; i++)
                    if (dock.Library.Labels.TryGetValue(LabelKey(computer, rows[i].File.FullPath), out var label))
                        rows[i] = rows[i] with { Label = label };
            Present(rows);
            dock.Remember(LocationRef.From(this));
            ApplyFilter();
        }
        catch (Exception ex) { if (version == revision) Status.Text = ex.Message; }
        finally
        {
            if (listing == current) listing = null;
            if (version == 1 || Environment.TickCount64 - started > 2000)
                Health.Log("files", $"folder request {Environment.TickCount64 - started}ms");
        }
    }

    void NewTab(object sender, RoutedEventArgs e) => Host.NewTab("", null);
    void NewWindow(object sender, RoutedEventArgs e) => dock.Browse(path, peer);
    void Home(object sender, RoutedEventArgs e) => Navigate(null);
    void Drives(object sender, RoutedEventArgs e) => Navigate("");
    void Reload(object sender, RoutedEventArgs e) => Refresh();
    internal void Refresh() => Navigate(path, peer);
    void Up(object sender, RoutedEventArgs e)
    {
        if (path != "") Navigate(Path.GetDirectoryName(Destination) ?? "", peer);
    }
    Selection Selected() => new(peer, Items.SelectedItems.Cast<Row>().Select(x => x.File.FullPath).ToArray());
    void Nearby(object sender, RoutedEventArgs e) => dock.Nearby(peer == null && Selected().Paths.Length > 0 ? Selected().Paths : null);
    void Open(object sender, MouseButtonEventArgs e)
    {
        if (Hit(e.OriginalSource) is { } row) Open(row);
    }
    void Open(Row row)
    {
        if (row.File.Folder)
        {
            Navigate(row.File.FullPath, peer);
        }
        else if (peer == null)
        {
            if (FolderTarget(row.File.FullPath) is string folder) Navigate(folder);
            else DockWindow.Launch(row.File.FullPath);
        }
        else dock.CopyFiles(peer, [row.File.FullPath], null, null);
    }
    Row? Hit(object sender) => sender is DependencyObject obj &&
        ItemsControl.ContainerFromElement(Items, obj) is ListBoxItem { DataContext: Row item } ? item : null;
    void Press(object sender, MouseButtonEventArgs e)
    {
        pressed = dragged == null && e.ClickCount == 1 && Hit(e.OriginalSource) is Row row
            ? new(row, Desktop.Pointer()) : null;
    }
    void Drag(object sender, MouseEventArgs e)
    {
        if (pressed is not { } gesture || dragQueued || dragged != null) return;
        if (e.LeftButton != MouseButtonState.Pressed || !Shell.LeftDown) { pressed = null; return; }
        // WPF also generates MouseMove when the layout changes under a stationary pointer.
        var delta = PointFromScreen(Desktop.Pointer()) - PointFromScreen(gesture.ScreenPoint);
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        // Exit the WPF input/hit-test callback before entering the native OLE loop.
        dragQueued = true;
        Dispatcher.InvokeAsync(() => BeginFileDrag(gesture), System.Windows.Threading.DispatcherPriority.Input);
    }
    void BeginFileDrag(PressedFile gesture)
    {
        dragQueued = false;
        if (!ReferenceEquals(pressed, gesture)) return;
        pressed = null;
        if (!IsLoaded || !Shell.LeftDown || dragged != null || !Items.Items.Contains(gesture.Row)) return;
        var selection = Items.SelectedItems.Contains(gesture.Row) ? Selected() : new Selection(peer, [gesture.Row.File.FullPath]);
        if (Items.IsMouseCaptureWithin) Mouse.Capture(null);
        if (!Shell.LeftDown) return;
        dragged = (Guid.NewGuid(), selection);
        try
        {
            if (selection.Peer != null) dock.StartRemoteDrag(dragged.Value.Id, selection.Peer, selection.Paths);
            using var guard = new FileDragGuard(new WindowInteropHelper(Host).Handle);
            DragDrop.DoDragDrop(Items, Data(dragged.Value), DragDropEffects.Copy);
        }
        catch (System.Runtime.InteropServices.COMException ex) { Status.Text = ex.Message; }
        finally
        {
            if (selection.Peer != null) dock.EndRemoteDrag(dragged.Value.Id);
            dragged = null;
            EndSpring(false);
        }
    }
    static DataObject Data((Guid Id, Selection Value) selection) =>
        SelectionData(selection.Id, selection.Value.Peer, selection.Value.Paths);
    internal static DataObject SelectionData(Guid id, Peer? device, string[] paths)
    {
        var data = new DataObject();
        data.SetData(Format, new MemoryStream(id.ToByteArray()), false);
        if (device == null) data.SetData(DataFormats.FileDrop, paths);
        return data;
    }
    internal static bool HasSelection(IDataObject data) => data.GetDataPresent(Format, false);
    internal static Guid SelectionId(IDataObject data)
    {
        if (data.GetData(Format, false) is not MemoryStream { Length: 16 } stream) return Guid.Empty;
        return new Guid(stream.ToArray());
    }
    static Selection? Read(IDataObject? data, (Guid Id, Selection Value)? source)
    {
        if (data == null) return null;
        if (source is { } s && SelectionId(data) == s.Id) return s.Value;
        return data.GetData(DataFormats.FileDrop) is string[] paths ? new Selection(null, paths) : null;
    }
    void Copy(object sender, RoutedEventArgs e)
    {
        var selection = Selected();
        if (selection.Paths.Length == 0) return;
        try
        {
            copied = (Guid.NewGuid(), selection);
            Clipboard.SetDataObject(Data(copied.Value), true);
            Status.Text = $"{selection.Paths.Length} copied. Open a destination and paste.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    void Paste(object sender, RoutedEventArgs e)
    {
        try { if (Read(Clipboard.GetDataObject(), copied) is { } s) Transfer(s, null, null); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    internal string? DropDescription(Row? target, Peer? inbox = null)
    {
        if (inbox != null) return $"Copy to {inbox.Name}   ·   Downloads\\ResDock";
        if (Items.ItemsSource == null || peer != null && !dock.Peers.Any(p => p.Id == peer.Id)) return null;
        var folder = target?.File.Folder == true ? target.File.FullPath : Destination;
        return folder.Length == 0 ? null : $"Copy to {peer?.Name ?? "This PC"}   ·   {folder}";
    }
    void ClearDropHint()
    {
        DropHint.Visibility = Visibility.Collapsed;
        Status.Visibility = Visibility.Visible;
    }
    void DescribeDrop(DragEventArgs e, Peer? inbox = null)
    {
        bool files = e.Data.GetDataPresent(Format) || e.Data.GetDataPresent(DataFormats.FileDrop);
        var hint = files ? DropDescription(Hit(e.OriginalSource), inbox) : null;
        e.Effects = hint != null ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Text = hint ?? "Choose a connected destination folder";
        DropHint.Visibility = Visibility.Visible;
        Status.Visibility = Visibility.Hidden;
        e.Handled = true;
    }
    void DragOverFiles(object sender, DragEventArgs e)
    {
        DescribeDrop(e);
        TrackFolder(e);
    }
    void Dropped(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var row = Hit(e.OriginalSource);
        bool allowed = DropDescription(row) != null;
        e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
        EndSpring(allowed);
        if (allowed) AcceptFiles(e.Data, row);
    }
    internal void AcceptFiles(IDataObject data, Row? row)
    {
        if (DropDescription(row) == null) { Status.Text = "Choose a connected destination folder."; return; }
        try
        {
            if (Read(data, dragged) is { } s) Transfer(s, row, null);
            else if (SelectionId(data) is var token && token != Guid.Empty)
            {
                string folder = row?.File.Folder == true ? row.File.FullPath : Destination;
                if (folder != "") dock.DropRemote(token, peer, folder);
            }
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    void Transfer(Selection s, Row? target, Peer? device)
    {
        var folder = target?.File.Folder == true ? target.File.FullPath : Destination;
        if (device == null && DropDescription(target) == null) { Status.Text = "Choose a destination drive or folder."; return; }
        dock.CopyFiles(s.Peer, s.Paths, device ?? peer, device == null ? folder : null);
    }
    void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.Left) Back(sender, new());
        else if (e.Key == Key.System && e.SystemKey == Key.Right) Forward(sender, new());
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.L) EditPath(sender, new());
        else if (Address.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Enter) GoAddress();
            else if (e.Key == Key.Escape) Items.Focus();
            else return;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            Query.Focus();
            Query.SelectAll();
        }
        else if (Query.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Escape) { Query.Clear(); Items.Focus(); }
            return;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.N) Change("folder");
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N) NewWindow(sender, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) Copy(sender, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V) Paste(sender, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) UndoCommand();
        else if (e.Key == Key.Space && Items.SelectedItem is Row selected) { if (!e.IsRepeat) PreviewItem(selected); }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.Control) SendAcross(false);
        else if (e.Key == Key.F6) SendAcross(true);
        else if (e.Key == Key.F5) Refresh();
        else if (e.Key == Key.F2) Rename(sender, e);
        else if (e.Key == Key.Delete) DeleteItems(sender, e);
        else if (e.Key == Key.Back && history.Count > 0) Back(sender, e);
        else if (e.Key == Key.Back) Up(sender, e);
        else if (e.Key == Key.Enter && Items.SelectedItem is Row row) Open(row);
        else return;
        e.Handled = true;
    }
    void NewFolder(object sender, RoutedEventArgs e) => Change("folder");
    void Rename(object sender, RoutedEventArgs e) { if (Items.SelectedItems.Count > 1) BatchRename(); else Change("rename"); }
    void DeleteItems(object sender, RoutedEventArgs e) => Change("delete");
    async void Change(string op)
    {
        var selection = Selected();
        if (path == "" || (op != "folder" && selection.Paths.Length != 1)) { Status.Text = "Choose one item inside a folder."; return; }
        string target = op == "folder" ? Destination : selection.Paths[0];
        try
        {
            string? name = null;
            if (op == "delete")
            {
                if (selection.Peer == null)
                {
                    if (MessageBox.Show(Host, $"Move {target} to the Windows Recycle Bin? Windows may permanently delete items that cannot be recycled.",
                        "Remove local item", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    Recycle(target);
                    Refresh();
                    return;
                }
                if (MessageBox.Show(Host, $"Permanently delete {target} on {peer?.Name ?? "this PC"}?",
                    "Delete file or empty folder", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            else
            {
                name = Microsoft.VisualBasic.Interaction.InputBox("Name", op == "folder" ? "New folder" : "Rename",
                    op == "folder" ? "" : Path.GetFileName(target));
                if (string.IsNullOrWhiteSpace(name)) return;
            }
            if (op == "rename")
            {
                var original = Items.SelectedItems.Cast<Row>().Single().File;
                await RenameSet(selection.Peer, [new(original, FileHost.Leaf(name!))]);
                return;
            }
            await dock.Request(selection.Peer, new(op, target, name));
            Refresh();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
