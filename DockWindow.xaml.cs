using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ResDock;

partial class Tile : Button
{
    public readonly string ItemPath;
    public readonly string Label;
    public List<AppWindow> Windows = [];
    readonly Border cpu = new() { Width = 0 }, memory = new() { Width = 0 };
    readonly StackPanel meters = new() { Visibility = Visibility.Hidden };
    readonly TextBlock detail = new() { Margin = new(0, 4, 0, 0) };
    readonly ToolTip tip = new();
    readonly TextBlock badge = new() { FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };

    public Tile(string path, string? shortcut = null)
    {
        ItemPath = path;
        bool app = Pins.IsApp(path);
        Label = Pins.Label(path);
        ImageSource? packageIcon = null;
        if (Desktop.IsPackage(path)) (Label, packageIcon) = Desktop.AppInfo(path);
        else
            if (app)
                try { Label = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 and < 50 } s ? s : Label; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        if (shortcut != null && !path.Equals(shortcut, StringComparison.OrdinalIgnoreCase) && shortcut.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            Label = Pins.Label(shortcut);
        Width = 56;
        AutomationProperties.SetName(this, Label);
        AutomationProperties.SetAutomationId(this, "app-" + Path.GetFileName(path));
        var stack = new StackPanel();
        if ((packageIcon ?? Desktop.Icon(shortcut ?? path)) is ImageSource icon)
            stack.Children.Add(new Image { Source = icon, Width = 36, Height = 36, Margin = new(0, 1, 0, 4) });
        else stack.Children.Add(new TextBlock { Text = Label[..1], FontSize = 24, Height = 41, HorizontalAlignment = HorizontalAlignment.Center });
        if (Pins.CanMeasure(path))
        {
            meters.Children.Add(Meter(cpu, "DockCpu"));
            meters.Children.Add(Meter(memory, "DockMemory"));
            stack.Children.Add(meters);
        }
        var grid = new Grid { Width = 52, Children = { stack } };
        grid.Children.Add(new Border
        {
            Child = badge,
            CornerRadius = new(8),
            MinWidth = 16,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new(0, 0, 1, 0)
        });
        ((Border)badge.Parent).SetResourceReference(Border.BackgroundProperty, "DockBadge");
        detail.SetResourceReference(TextBlock.ForegroundProperty, "DockMuted");
        Content = normal = grid;
        artwork = stack.Children[0] as Image;
        tip.Content = new StackPanel { Children = { new TextBlock { Text = Label, FontWeight = FontWeights.SemiBold }, detail } };
        ToolTip = tip;
    }

    static Border Meter(Border fill, string color)
    {
        fill.SetResourceReference(Border.BackgroundProperty, color);
        fill.HorizontalAlignment = HorizontalAlignment.Left;
        fill.CornerRadius = new(2);
        var track = new Border
        {
            Width = 34,
            Height = 3,
            Margin = new(0, 2, 0, 0),
            CornerRadius = new(2),
            Child = fill
        };
        track.SetResourceReference(Border.BackgroundProperty, "DockTrack");
        return track;
    }

    // Each presentation has its own visuals but follows the same live readings.
    internal StackPanel GroupMeters(bool compact = false)
    {
        var panel = new StackPanel();
        if (compact) panel.LayoutTransform = new ScaleTransform(.5, .5);
        panel.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = meters });
        foreach (var (source, color) in new[] { (cpu, "DockCpu"), (memory, "DockMemory") })
        {
            var fill = new Border();
            fill.SetBinding(WidthProperty, new Binding(nameof(Width)) { Source = source });
            panel.Children.Add(Meter(fill, color));
        }
        return panel;
    }

    internal void UpdateMeters(Snapshot snapshot)
    {
        var u = snapshot.Stats.GetValueOrDefault(ItemPath);
        // Reserve the same space when stopped so the icons stay aligned.
        meters.Visibility = u is { Count: > 0 } ? Visibility.Visible : Visibility.Hidden;
        cpu.Width = u?.Cpu is double c ? 34 * Math.Sqrt(Math.Clamp(c / 100, 0, 1)) : 0;
        memory.Width = u != null && snapshot.Ram > 0 ? 34 * Math.Sqrt(Math.Clamp((double)u.Bytes / snapshot.Ram, 0, 1)) : 0;
    }

    public void Update(Snapshot snapshot, nint foreground)
    {
        UpdateMeters(snapshot);
        if (!Pins.IsApp(ItemPath))
        {
            detail.Text = ItemPath;
            detail.MaxWidth = 380;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            AutomationProperties.SetHelpText(this, ItemPath);
            return;
        }
        Windows = snapshot.Windows.Where(w => ItemPath.Equals(w.Path, StringComparison.OrdinalIgnoreCase)).ToList();
        badge.Text = Windows.Count > 1 ? Windows.Count.ToString() : "";
        ((Border)badge.Parent).Visibility = Windows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (Windows.Any(w => w.Handle == foreground)) SetResourceReference(BackgroundProperty, "DockSelected");
        else Background = Brushes.Transparent;
        var u = snapshot.Stats.GetValueOrDefault(ItemPath);
        string usage = u == null ? Windows.Count == 0 ? "Pinned" : "Metrics unavailable" :
            $"CPU  {u.Cpu?.ToString("0.0") ?? "…"}%    RAM  {u.Bytes / 1048576d:N0} MiB\n{u.Count} {(u.Count == 1 ? "process" : "processes")}  ·  {Windows.Count} {(Windows.Count == 1 ? "window" : "windows")}";
        detail.Text = usage;
        AutomationProperties.SetHelpText(this, usage);
        Opacity = Windows.Count == 0 ? .78 : 1;
    }
}

public partial class DockWindow : Window
{
    readonly PinOverlay overlay;
    readonly WindowsPins? windowsPins;
    readonly List<string> pins;
    readonly Sampler sampler = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    readonly StringComparer comparer = StringComparer.OrdinalIgnoreCase;
    bool sampling, trayBusy;
    nint dockHandle, previousWindow;

    // Automation and some input methods can activate WPF even with WS_EX_NOACTIVATE.
    readonly Desktop.ForegroundHandler onForeground;
    nint hook;
    nint CurrentApp()
    {
        var foreground = Desktop.GetForegroundWindow();
        return foreground == dockHandle ? previousWindow : foreground;
    }
    internal int Samples { get; private set; }
    internal Snapshot? Latest { get; private set; }

    public DockWindow() : this(new Pins()) { }

    internal DockWindow(Pins storage, Preferences? config = null, bool safe = false)
    {
        overlay = new PinOverlay(storage);
        pins = overlay.Visible;
        // Tests use isolated storage and inject fixtures instead of reading Explorer.
        windowsPins = config == null ? new WindowsPins() : null;
        onForeground = (_, _, hwnd, _, _, _, _) => previousWindow = hwnd;
        InitializeComponent();
        EnablePinDrops();
        preferences = config ?? new Preferences();
        dodgeTimer.Tick += (_, _) => CheckDodge();
        Configure(safe ? new DockOptions(SyncWindowsPins: false) : preferences.Load());
        SetPinSync(options.SyncWindowsPins);
        SourceInitialized += (_, _) =>
        {
            dockHandle = new WindowInteropHelper(this).Handle;
            Desktop.NoActivate(dockHandle);
            previousWindow = Desktop.GetForegroundWindow();
            hook = Desktop.SetWinEventHook(3, 3, 0, onForeground, 0, 0, 2); // EVENT_SYSTEM_FOREGROUND, skip own process
        };
        SizeChanged += (_, _) => Position();
        timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Refresh(); timer.Start();
            if (safe) MessageBox.Show("ResDock started in safe mode. Desktop, sharing and taskbar hiding are off for this session. Your saved preferences are unchanged.", "ResDock");
            if (windowsPins != null)
                try { SetExtras(options, false); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "ResDock"); }
            if (options.HideTaskbar)
                try { SetSuppression(true); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "ResDock"); }
        };
        Closed += (_, _) =>
        {
            if (dragging != null) EndDrag();
            timer.Stop();
            settings?.Close();
            dodgeTimer.Stop();
            if (hook != 0) Desktop.UnhookWinEvent(hook);
            var restore = guard == null ? Task.CompletedTask : Task.Run(guard.Dispose);
            guard = null;
            shutdown = Task.WhenAll(restore, StopExtras());
        };
    }

    // Keep the instance lock until the workers and Explorer helper have finished.
    // Join them only after WPF has returned from its message loop.
    Task shutdown = Task.CompletedTask;
    internal void WaitForShutdown() => shutdown.GetAwaiter().GetResult();

    async void Refresh()
    {
        if (sampling) return;
        sampling = true;
        try
        {
            UpdateDisplay();
            PollPins();
            if ((options.FollowAccent && options.Theme == "Blue") || SystemParameters.HighContrast != highContrast)
            {
                highContrast = SystemParameters.HighContrast;
                RefreshTheme();
            }
            Time.Text = DateTime.Now.ToString("HH:mm");
            Date.Text = DateTime.Now.ToString("ddd d MMM");
            var saved = pins.Where(Pins.CanMeasure).ToArray();
            var sample = await Task.Run(() => sampler.Read(saved));
            if (openGroups > 0)
            {
                // Keep the popup and drag targets stable while sampling.
                foreach (var tile in tiles.Values) tile.UpdateMeters(sample);
                return;
            }
            if (openMenus != 0 || dragging != null) return;
            Latest = sample;
            RenderApps(Latest);
            Samples++;
            Position();
        }
        finally { sampling = false; }
    }

    void RenderApps(Snapshot snapshot)
    {
        if (dragging != null) return;
        var running = snapshot.Windows.Select(w => w.Path).ToHashSet(comparer);
        var order = pins.Concat(tiles.Keys.Where(running.Contains)).Concat(running).Distinct(comparer).ToList();
        foreach (var old in tiles.Keys.Except(order, comparer).ToList()) tiles.Remove(old);
        var foreground = CurrentApp();
        foreach (var path in order)
        {
            if (!tiles.TryGetValue(path, out var tile))
            {
                tiles[path] = tile = new Tile(path, overlay.LaunchPath(path)) { Style = (Style)FindResource(typeof(Button)) };
                EnableDrag(tile);
                tile.StyleTile(options);
                tile.MouseEnter += (_, _) => { if (dragging == null) tile.Magnify(options, true); };
                tile.MouseLeave += (_, _) => tile.Magnify(options, false);
                tile.Click += (_, _) => { if (tile.Members.Length > 1) OpenGroup(tile); else Switch(tile); };
                tile.PreviewMouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (tile.Members.Length > 1) ManageGroup(tile);
                    else AppMenu(tile);
                };
                tile.PreviewMouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle && tile.Members.Length == 1) Launch(overlay.LaunchPath(path)); };
                tile.MouseWheel += (_, e) =>
                {
                    if (tile.Members.Length > 1 || tile.Windows.Count < 2 || Strip.ScrollableWidth > 0) return;
                    e.Handled = true;
                    var ordered = tile.Windows.OrderBy(w => w.Handle).ToList();
                    int index = ordered.FindIndex(w => w.Handle == CurrentApp());
                    Activate(ordered[index < 0 ? 0 : (index + (e.Delta < 0 ? 1 : -1) + ordered.Count) % ordered.Count]);
                };
            }
            tile.Update(snapshot, foreground);
        }
        var blocks = Blocks(order);
        var heads = blocks.Select(g => g[0]).ToHashSet();
        foreach (var old in Apps.Children.Cast<Tile>().Where(t => !heads.Contains(t)).ToList()) Apps.Children.Remove(old);
        for (int i = 0; i < blocks.Count; i++)
        {
            var tile = blocks[i][0];
            tile.Display(blocks[i], foreground, blocks[i].Length > 1 ? overlay.GroupName(tile.ItemPath) : "");
            if (focusApps is { Count: > 0 } && !SystemParameters.HighContrast &&
                !blocks[i].Any(t => focusApps.Contains(t.ItemPath) || t.Windows.Any(w => focusApps.Contains(w.Path))))
                tile.Opacity = .45;
            if (Apps.Children.IndexOf(tile) != i)
            {
                Apps.Children.Remove(tile);
                Apps.Children.Insert(i, tile);
            }
        }
    }

    internal static void Launch(string path)
    {
        if (!Desktop.IsPackage(path) && !File.Exists(path) && !Directory.Exists(path))
        {
            MessageBox.Show("This pin is unavailable. Check the original location or unpin it.\n\n" + path, "ResDock");
            return;
        }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        { MessageBox.Show(e.Message, "ResDock"); }
    }

    void Activate(AppWindow window, bool toggle = false)
    {
        if (!Desktop.Activate(window, toggle && CurrentApp() == window.Handle)) Refresh();
    }

    void Switch(Tile tile)
    {
        if (components?.Enabled.DesktopOverlay == true && Path.IsPathFullyQualified(tile.ItemPath) && Directory.Exists(tile.ItemPath))
            components.Browse(tile.ItemPath);
        else if (tile.Windows.Count == 0) Launch(overlay.LaunchPath(tile.ItemPath));
        else if (tile.Windows.Count == 1) Activate(tile.Windows[0], true);
        else AppMenu(tile);
    }

    internal static ContextMenu FileMenu(FrameworkElement owner)
    {
        var menu = Popup(owner);
        menu.Placement = PlacementMode.MousePoint;
        return menu;
    }

    static ContextMenu Popup(FrameworkElement owner) => new()
    {
        PlacementTarget = owner,
        Placement = PlacementMode.Top,
        MaxWidth = 440,
        MaxHeight = 500,
        Background = (Brush)Application.Current.FindResource("DockPopup"),
        Foreground = (Brush)Application.Current.FindResource("DockText"),
        BorderBrush = (Brush)Application.Current.FindResource("DockRim"),
        Padding = new(4)
    };

    internal static void Add(ContextMenu menu, string label, Action action)
    {
        var item = new MenuItem { Header = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 }, Padding = new(8, 6, 12, 6) };
        AutomationProperties.SetName(item, label);
        item.Click += (_, _) => { menu.IsOpen = false; action(); };
        menu.Items.Add(item);
    }

    void OpenTaskManager(object sender, RoutedEventArgs e) => LaunchTaskManager();
    static void LaunchTaskManager() =>
        Launch(Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"));

    void CloseWindow(AppWindow window)
    {
        if (!Desktop.RequestClose(window))
        {
            notice.Text = "Window unavailable or Windows blocked the close request.";
            dropNotice.IsOpen = true;
            dismiss.Start();
        }
        Refresh();
    }

    internal ContextMenu AppMenu(Tile tile, Tile? anchor = null)
    {
        var menu = Popup(anchor ?? tile);
        foreach (var w in tile.Windows) Add(menu, w.Title, () => Activate(w));
        if (tile.Windows.Count > 0) menu.Items.Add(new Separator());
        Add(menu, "Launch " + tile.Label, () => Launch(overlay.LaunchPath(tile.ItemPath)));
        int index = pins.FindIndex(p => comparer.Equals(p, tile.ItemPath));
        if (index < 0) Add(menu, "Pin to ResDock", () => Edit(p => p.Add(tile.ItemPath)));
        else
        {
            Add(menu, overlay.Imported(tile.ItemPath) ? "Hide Windows pin in ResDock" : "Unpin from ResDock",
                () => Edit(p => p.RemoveAt(index)));
            if (anchor == null) AddMoves(menu, tile);
        }
        if (tile.Windows.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var window in tile.Windows)
            {
                string label = tile.Windows.Count == 1 ? "Close window" : "Close — " + window.Title;
                Add(menu, label, () => CloseWindow(window));
            }
        }
        ShowDockMenu(menu, tile.Label);
        return menu;
    }

    bool Edit(Action<List<string>> change, string[][]? groups = null)
    {
        var next = pins.ToList();
        change(next);
        try { overlay.Edit(next, groups); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { MessageBox.Show(e.Message, "ResDock"); return false; }
        PollPins();
        if (Latest != null) RenderApps(Latest);
        return true;
    }

    void ScrollApps(object sender, MouseWheelEventArgs e)
    {
        if (Strip.ScrollableWidth <= 0) return;
        Strip.ScrollToHorizontalOffset(Strip.HorizontalOffset - Math.Sign(e.Delta) * 112);
        e.Handled = true;
    }

    void Shortcut(object sender, RoutedEventArgs e) => Send(((Button)sender).Tag is string key ? key == "Tab" ? '\t' : key[0] : '\0');
    void Send(char key)
    {
        if (!Shell.Shortcut(key)) MessageBox.Show("Release any modifier keys and try again.", "ResDock");
    }
    async void FocusTrayShortcut()
    {
        if (guard != null) await guard.ExposeTray();
        if (IsVisible) Send('B');
    }
    void FocusTray(object sender, MouseButtonEventArgs e) { e.Handled = true; FocusTrayShortcut(); }
    async void OpenTray(object sender, RoutedEventArgs e)
    {
        if (trayBusy) return;
        trayBusy = true;
        try
        {
            if (!await Shell.ToggleOverflow().WaitAsync(TimeSpan.FromSeconds(3)) && IsVisible) TrayUnavailable();
        }
        catch (TimeoutException) { if (IsVisible) TrayUnavailable(); }
        finally { trayBusy = false; }
    }

    void TrayUnavailable()
    {
        if (guard == null) Send('B');
        else
        {
            notice.Text = "Tray unavailable. Right-click the chevron to reveal the taskbar.";
            dropNotice.IsOpen = true;
            dismiss.Start();
        }
    }

    void Menu(object sender, RoutedEventArgs e)
    {
        var menu = Popup((Button)sender);
        Add(menu, "Dock settings…", ShowSettings);
        components?.AddCommands(menu);
        menu.Items.Add(new Separator());
        Add(menu, "Show desktop", () => Send('D'));
        Add(menu, "Resource widgets", ShowWidgets);
        Add(menu, "Windows Widgets", () => Send('W'));
        Add(menu, "Focus notification area", FocusTrayShortcut);
        menu.Items.Add(new Separator());
        Add(menu, "Exit ResDock", () =>
        {
            // Release the popup's capture while WPF's input thread is still running.
            // Releasing it during dispatcher teardown can hang tablet enumeration.
            Mouse.Capture(null);
            Dispatcher.InvokeAsync(() => Application.Current.Shutdown(), DispatcherPriority.ContextIdle);
        });
        ShowDockMenu(menu, null);
    }

    internal void ShowDockMenu(ContextMenu menu, string? title)
    {
        StyleMenu(menu, title);
        ShowMenu(menu);
    }

    static readonly ResourceDictionary menuStyles = new() { Source = new Uri("MenuTemplates.xaml", UriKind.Relative) };
    internal static void StyleMenu(ContextMenu menu, string? title)
    {
        menu.Tag = title;
        menu.Template = (ControlTemplate)menuStyles["DockMenuTemplate"];
        foreach (Control row in menu.Items)
            row.Template = (ControlTemplate)menuStyles[row is Separator ? "DockMenuDivider" : "DockMenuRow"];
        if (title != null)
        {
            menu.Opened += (_, _) =>
            {
                menu.UpdateLayout();
                if (menu.Template.FindName("MenuName", menu) is TextBlock label)
                    label.Width = Math.Max(0, Math.Floor(menu.ActualHeight) - 20);
            };
        }
    }
}
