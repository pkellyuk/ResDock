using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace ResDock;

internal partial class FileView : Window
{
    internal record Row(FileEntry File, ImageSource? Icon, bool Alias = false)
    {
        public string Name => File.Name;
        public bool Shortcut => Alias || Extension is "LNK" or "URL";
        public string Kind => Icon != null ? "Native" : !File.Folder ? "File" :
            Path.GetPathRoot(File.FullPath) == File.FullPath ? "Drive" : "Folder";
        public string Detail => Kind == "Drive" ? "Local drive" : Shortcut ? "Shortcut" : File.Detail;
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
    static (string Id, Selection Value)? copied, dragged;
    readonly DockWindow dock;
    string? path;
    Peer? peer;
    sealed record PressedFile(Row Row, Point ScreenPoint);
    PressedFile? pressed;
    bool dragQueued;
    int revision;
    static string HomePath => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    internal bool Remote => peer != null;
    string Destination => path ?? HomePath;

    internal FileView(DockWindow dock)
    {
        InitializeComponent();
        this.dock = dock;
        PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        Items.LostMouseCapture += (_, _) => pressed = null;
        Deactivated += (_, _) => pressed = null;
        StateChanged += (_, _) =>
        {
            bool maximized = WindowState == WindowState.Maximized;
            FileFrame.CornerRadius = new(maximized ? 0 : 12);
            MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
            System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, maximized ? "Restore" : "Maximize");
        };
        Activated += (_, _) => UpdatePlaces();
        UpdatePlaces();
        Closed += (_, _) => revision++;
    }

    void MinimizeFiles(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void CloseFiles(object sender, RoutedEventArgs e) => Close();
    void MaximizeFiles(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    internal void UpdatePlaces()
    {
        NearbyButton.Visibility = dock.CanShare ? Visibility.Visible : Visibility.Collapsed;
        if (peer != null && !dock.Peers.Any(p => p.Id == peer.Id))
        {
            Navigate(null);
            Status.Text = "This device has been unpaired.";
        }
        Places.Children.Clear();
        PeerTitle.Visibility = dock.Peers.Any() ? Visibility.Visible : Visibility.Collapsed;
        foreach (var computer in dock.Peers)
        {
            var go = new Button { Uid = "\uE7F8", HorizontalContentAlignment = HorizontalAlignment.Left, Content = computer.Name, ToolTip = computer.ToString(), Tag = computer };
            go.AllowDrop = true;
            go.Drop += (_, e) =>
            {
                e.Handled = true;
                e.Effects = DragDropEffects.Copy;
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
        if (remember && revision > 0 && (path != folder || peer?.Id != computer?.Id))
            history.Push((path, peer));
        BackButton.IsEnabled = history.Count != 0;
        Query.Clear();
        HomeButton.SetResourceReference(BackgroundProperty, folder == null ? "DockSelected" : "FileClear");
        PcButton.SetResourceReference(BackgroundProperty, folder == "" && computer == null ? "DockSelected" : "FileClear");
        Heading.Text = folder == null ? "Desktop" : folder == "" ? computer?.Name ?? "This PC" :
            Path.GetFileName(folder) is { Length: > 0 } name ? name : folder;
        int version = ++revision;
        path = folder;
        peer = computer;
        Location.Text = folder == null ? "Desktop" : $"{computer?.Name ?? "This PC"}   {folder}";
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
            else list = (await dock.Files.Request(computer, new("list", folder))).Items!;
            if (version != revision) return;
            var rows = await Task.Run(() => list.Select((f, i) =>
                new Row(f, computer == null && i < 160 && !f.Folder && Pins.CanMeasure(f.FullPath) ? Desktop.Icon(f.FullPath) : null)).ToArray());
            if (version != revision) return;
            Items.ItemsSource = rows;
            ApplyFilter();
        }
        catch (Exception ex) { if (version == revision) Status.Text = ex.Message; }
    }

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
        dragged = (Guid.NewGuid().ToString(), selection);
        try
        {
            using var guard = new FileDragGuard(new WindowInteropHelper(this).Handle);
            DragDrop.DoDragDrop(Items, Data(dragged.Value), DragDropEffects.Copy);
        }
        catch (System.Runtime.InteropServices.COMException ex) { Status.Text = ex.Message; }
        finally { dragged = null; }
    }
    static DataObject Data((string Id, Selection Value) selection)
    {
        var data = new DataObject(Format, selection.Id);
        if (selection.Value.Peer == null) data.SetData(DataFormats.FileDrop, selection.Value.Paths);
        return data;
    }
    static Selection? Read(IDataObject? data, (string Id, Selection Value)? source)
    {
        if (data == null) return null;
        if (source is { } s && data.GetData(Format) is string id && s.Id == id) return s.Value;
        return data.GetData(DataFormats.FileDrop) is string[] paths ? new Selection(null, paths) : null;
    }
    void Copy(object sender, RoutedEventArgs e)
    {
        var selection = Selected();
        if (selection.Paths.Length == 0) return;
        try
        {
            copied = (Guid.NewGuid().ToString(), selection);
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
    void DragOverFiles(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(Format) || e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    void Dropped(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.Copy;
        AcceptFiles(e.Data, Hit(e.OriginalSource));
    }
    internal void AcceptFiles(IDataObject data, Row? row)
    {
        try
        {
            if (Read(data, dragged) is { } s) Transfer(s, row, null);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    void Transfer(Selection s, Row? target, Peer? device)
    {
        var folder = target?.File.Folder == true ? target.File.FullPath : Destination;
        if (device == null && folder == "") { Status.Text = "Choose a destination drive or folder."; return; }
        dock.CopyFiles(s.Peer, s.Paths, device ?? peer, device == null ? folder : null);
    }
    void Keys(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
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
    void Rename(object sender, RoutedEventArgs e) => Change("rename");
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
                if (MessageBox.Show(this, $"Permanently delete {target} on {peer?.Name ?? "this PC"}?",
                    "Delete file or empty folder", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            else
            {
                name = Microsoft.VisualBasic.Interaction.InputBox("Name", op == "folder" ? "New folder" : "Rename",
                    op == "folder" ? "" : Path.GetFileName(target));
                if (string.IsNullOrWhiteSpace(name)) return;
            }
            await dock.Files.Request(selection.Peer, new(op, target, name));
            Refresh();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
