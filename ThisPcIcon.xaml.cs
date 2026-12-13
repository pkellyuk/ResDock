using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace ResDock;

internal partial class ThisPcIcon : Window
{
    internal record Link(string Path, string Label, double X, double Y);
    const string DevicePrefix = "device:";
    readonly Dictionary<string, Link> remembered = [];
    readonly DockWindow dock;
    readonly string file;
    readonly Dictionary<Button, Link> links = [];
    internal ThisPcIcon(DockWindow dock, string? layout = null)
    {
        InitializeComponent();
        this.dock = dock;
        file = layout ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResDock", "desktop.json");
        ResizeBoard();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Desktop.NoActivate(handle);
            HwndSource.FromHwnd(handle)?.AddHook(KeepBelowApps);
        };
        Loaded += (_, _) =>
        {
            Desktop.Lower(new WindowInteropHelper(this).Handle);
            SystemParameters.StaticPropertyChanged += Changed;
        };
        Closed += (_, _) => SystemParameters.StaticPropertyChanged -= Changed;
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
                Dispatcher.InvokeAsync(() =>
                {
                    if (!IsLoaded) return;
                    WindowState = WindowState.Normal;
                    Desktop.Lower(new WindowInteropHelper(this).Handle);
                });
        };
        Link[] saved = [];
        try { if (File.Exists(file)) saved = JsonSerializer.Deserialize<Link[]>(File.ReadAllText(file)) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        var main = saved.FirstOrDefault(l => l?.Path == "") ?? new("", "This PC", 10, 10);
        Attach(OpenDrives, main);
        foreach (var item in saved)
        {
            if (item is not { Path.Length: > 0, Label.Length: > 0 }) continue;
            if (item.Path.StartsWith(DevicePrefix, StringComparison.Ordinal)) remembered[item.Path] = item;
            else if (Path.IsPathFullyQualified(item.Path) && char.IsAsciiLetter(item.Path[0])) AddLink(item);
        }
        UpdateDevices();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowPosition
    {
        public nint Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    // The nearly transparent background accepts desktop drops and right-clicks.
    // It must never rise above an application, even during activation or restore.
    static nint KeepBelowApps(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_MOUSEACTIVATE = 0x21, WM_WINDOWPOSCHANGING = 0x46;
        const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
        if (message == WM_MOUSEACTIVATE)
        {
            handled = true;
            return 3; // MA_NOACTIVATE: deliver the click without activating the overlay.
        }
        if (message == WM_WINDOWPOSCHANGING && lParam != 0)
        {
            var pos = Marshal.PtrToStructure<WindowPosition>(lParam);
            if ((pos.Flags & SWP_NOZORDER) == 0) pos.InsertAfter = 1; // HWND_BOTTOM
            pos.Flags |= SWP_NOACTIVATE;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        return 0;
    }

    internal void UpdateDevices()
    {
        var peers = dock.Peers.OrderBy(p => p.Name).ToArray();
        foreach (var button in links.Keys.Where(b => b.Tag is Peer).ToArray())
        {
            var old = links[button];
            remembered[old.Path] = old;
            links.Remove(button);
            Board.Children.Remove(button);
        }
        foreach (var peer in peers)
        {
            var id = DevicePrefix + peer.Id;
            var location = remembered.Remove(id, out var previous)
                ? new Point(previous.X, previous.Y) : FreeSpot(new Point(10, 10));
            var button = new Button { Content = peer.Name, Tag = peer, ToolTip = peer.ToString(),
                ContentTemplate = (DataTemplate)FindResource("ComputerIcon") };
            AutomationProperties.SetName(button, peer.Name);
            Board.Children.Add(button);
            Attach(button, new Link(id, peer.Name, location.X, location.Y));
        }
    }

    void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.WorkArea)) ResizeBoard();
    }
    void ResizeBoard()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left; Top = area.Top; Width = area.Width; Height = area.Height;
        foreach (var (button, link) in links.ToArray()) Position(button, new(link.X, link.Y));
    }

    internal void Position(Button button, Point p)
    {
        var x = Math.Round(Math.Clamp(p.X, 0, Math.Max(0, Width - button.Width)));
        var y = Math.Round(Math.Clamp(p.Y, 0, Math.Max(0, Height - button.Height)));
        Canvas.SetLeft(button, x);
        Canvas.SetTop(button, y);
        links[button] = links[button] with { X = x, Y = y };
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(links.Values.Concat(remembered.Values)));
        File.Move(file + ".tmp", file, true);
    }

    void Attach(Button button, Link link)
    {
        links[button] = link;
        Position(button, new(link.X, link.Y));
        Point start = default, origin = default;
        bool moved = false, released = false;
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(Board);
            origin = new(Canvas.GetLeft(button), Canvas.GetTop(button));
            moved = released = false;
        };
        button.PreviewMouseMove += (_, e) =>
        {
            if (!button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(Board) - start;
            if (!moved && delta.Length < SystemParameters.MinimumHorizontalDragDistance) return;
            moved = true;
            Panel.SetZIndex(button, 1);
            Position(button, origin + delta);
        };
        button.PreviewMouseLeftButtonUp += (_, _) => released = true;
        button.LostMouseCapture += (_, _) =>
        {
            if (!moved) return;
            Panel.SetZIndex(button, 0);
            if (!released) { Position(button, origin); return; }
            var target = TargetAt(Mouse.GetPosition(Board), button);
            if (button != OpenDrives && button.Tag == null && target != null)
            {
                Position(button, origin);
                CopyTo(target, [links[button].Path]);
            }
            else Run(Save);
        };
        button.Click += (_, _) => { if (!moved) Open(button); };
    }

    void Open(Button button)
    {
        if (button.Tag is Peer peer) { dock.Browse("", peer); return; }
        string path = links[button].Path;
        if (path == "" || Directory.Exists(path)) dock.Browse(path);
        else if (FileView.FolderTarget(path) is string folder) dock.Browse(folder);
        else DockWindow.Launch(path);
    }

    void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "ResDock desktop"); }
    }

    void AddLink(Link link)
    {
        var path = link.Path;
        bool folder = Directory.Exists(path);
        var row = new FileView.Row(new(path, folder, 0, 0), !folder && Pins.CanMeasure(path) ? Desktop.Icon(path) : null, true);
        var button = new Button { ToolTip = path, Content = new StackPanel
        {
            Style = (Style)FindResource("Shadow"),
            Children =
            {
                new ContentControl { Content = row, ContentTemplate = (DataTemplate)FindResource("FileArtwork") },
                new TextBlock { Text = link.Label, Style = (Style)FindResource("Caption") }
            }
        }};
        AutomationProperties.SetName(button, link.Label);
        Board.Children.Add(button);
        Attach(button, link);
    }

    internal void Pin(string path, Point? point = null)
    {
        path = FileHost.Local(path);
        var p = FreeSpot(point ?? new Point(10, 10));
        string label = Path.GetFileName(path);
        if (label.Length == 0) label = path;
        if (label.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) label = Path.GetFileNameWithoutExtension(label);
        AddLink(new(path, label, p.X, p.Y));
        Save();
    }

    Point FreeSpot(Point p)
    {
        for (int i = 0; i < links.Count && links.Values.Any(l => Math.Abs(l.X - p.X) < 100 && Math.Abs(l.Y - p.Y) < 98); i++)
        {
            p.Y += 102;
            if (p.Y + 100 > Height) { p.Y = 10; p.X += 104; }
            if (p.X + 100 > Width) p.X = 10;
        }
        return p;
    }

    void BoardMenu(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var button = links.Keys.FirstOrDefault(b => b.IsMouseOver);
        var p = e.GetPosition(Board);
        var menu = DockWindow.FileMenu(Board);
        void Add(string name, Action action) => DockWindow.Add(menu, name, () => Run(action));
        string title = "Desktop";
        if (button != null)
        {
            var item = links[button];
            title = item.Label;
            Add("Open", () => Open(button));
            if (button.Tag is Peer peer)
            {
                Add("Send files…", () =>
                {
                    var picker = new OpenFileDialog { Multiselect = true };
                    if (picker.ShowDialog() == true) dock.CopyFiles(null, picker.FileNames, peer, null);
                });
                Add("Manage devices", () => dock.Nearby());
            }
            else if (button != OpenDrives)
            {
                Add("Open file location", () => dock.Browse(Path.GetDirectoryName(item.Path) ?? ""));
                Add("Copy", () => Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { item.Path }));
                if (Directory.Exists(item.Path))
                    Add("Paste into folder", () => CopyTo(button, Clipboard.GetFileDropList().Cast<string>().ToArray()));
                Add("Copy path", () => Clipboard.SetText(item.Path));
                Add("Rename shortcut", () =>
                {
                    var name = Microsoft.VisualBasic.Interaction.InputBox("Shortcut name", "Rename shortcut", item.Label).Trim();
                    if (name.Length == 0) return;
                    links[button] = item with { Label = name };
                    ((TextBlock)((StackPanel)button.Content).Children[1]).Text = name;
                    AutomationProperties.SetName(button, name);
                    Save();
                });
                Add("Remove shortcut", () => { links.Remove(button); Board.Children.Remove(button); Save(); });
            }
            else Add("Reset position", () => { Position(button, new(10, 10)); Save(); });
            menu.Items.Add(new Separator());
        }
        Add("Paste shortcut", () => { foreach (var path in Clipboard.GetFileDropList().OfType<string>()) Pin(path, p); });
        Add("Desktop files", () => dock.Browse(null));
        Add("Add file shortcut…", () =>
        {
            var picker = new OpenFileDialog { Multiselect = true };
            if (picker.ShowDialog() == true) foreach (var path in picker.FileNames) Pin(path, p);
        });
        Add("Add folder shortcut…", () =>
        {
            var picker = new OpenFolderDialog();
            if (picker.ShowDialog() == true) Pin(picker.FolderName, p);
        });
        Add("New folder…", () =>
        {
            var name = Microsoft.VisualBasic.Interaction.InputBox("Folder name", "New desktop folder").Trim();
            if (name.Length == 0) return;
            var folder = FileHost.MakeFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name);
            Pin(folder, p);
        });
        Add("Arrange icons", () =>
        {
            int i = 0, rows = Math.Max(1, (int)((Height - 20) / 102));
            foreach (var b in links.Keys.ToArray())
            {
                Position(b, new(10 + i / rows * 104, 10 + i % rows * 102));
                i++;
            }
            Save();
        });
        Add("Dock settings…", dock.ShowSettings);
        dock.ShowDockMenu(menu, title);
    }

    void DragOverBoard(object sender, DragEventArgs e)
    {
        e.Effects = Pins.Effect(e.Data, e.AllowedEffects);
        if (TargetAt(e.GetPosition(Board)) != null && e.Effects != DragDropEffects.None)
            e.Effects = e.AllowedEffects & DragDropEffects.Copy;
        e.Handled = true;
    }
    Button? TargetAt(Point point, Button? except = null) => links.Keys.FirstOrDefault(b =>
        b != except && b != OpenDrives && new Rect(Canvas.GetLeft(b), Canvas.GetTop(b), b.Width, b.Height).Contains(point) &&
        (b.Tag is Peer || Directory.Exists(links[b].Path)));

    void CopyTo(Button target, string[] paths)
    {
        if (paths.Length == 0) return;
        if (target.Tag is Peer peer) dock.CopyFiles(null, paths, peer, null);
        else dock.CopyFiles(null, paths, null, links[target].Path);
    }

    void Dropped(object sender, DragEventArgs e)
    {
        DragOverBoard(sender, e);
        if (e.Effects == DragDropEffects.None || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        var p = e.GetPosition(Board);
        if (TargetAt(p) is Button target) CopyTo(target, paths);
        else Run(() => { foreach (var path in paths) Pin(path, p); });
    }
}
