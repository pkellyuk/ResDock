using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ResDock;

internal partial class FileWindow : Window
{
    internal sealed class Group
    {
        internal readonly StackPanel Strip = new() { Orientation = Orientation.Horizontal };
        internal readonly ContentControl Body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        internal readonly DockPanel Panel = new();
        internal readonly Dictionary<FileView, Button> Tabs = [];
        internal FileView Current => (FileView)Body.Content;
    }
    readonly FileSession dock;
    readonly Group left;
    Group? right;
    Group focused;
    readonly Stack<LocationRef> closed = [];
    internal FileView Active => focused.Current;
    internal bool Remote => Active.Remote;
    internal bool SplitVisible => right != null;
    internal IEnumerable<FileView> Panes => left.Tabs.Keys.Concat(right?.Tabs.Keys.AsEnumerable() ?? []);

    internal FileWindow(FileSession session)
    {
        InitializeComponent();
        dock = session;
        left = focused = CreateGroup(0);
        AddPane(left);
        StateChanged += (_, _) =>
        {
            bool maximized = WindowState == WindowState.Maximized;
            FileFrame.CornerRadius = new(maximized ? 0 : 12);
            MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
            AutomationProperties.SetName(MaximizeButton, maximized ? "Restore" : "Maximize");
        };
        SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource)?.AddHook(FolderMoveEnded);
        Closing += (_, _) => RememberPosition();
        Activated += (_, _) => UpdatePlaces();
        Closed += (_, _) => { foreach (var pane in Panes.ToArray()) pane.Dispose(); };
    }

    internal void BringFolderForward()
    {
        if (!IsVisible) return;
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        // Windows may deny focus to a background process. In that case raise
        // the window once and immediately return it to the normal window band.
        if (!Activate() && !Topmost)
        {
            Topmost = true;
            Topmost = false;
        }
        Active.Items.Focus();
    }

    Group CreateGroup(int column)
    {
        var group = new Group();
        var tabs = new DockPanel { Margin = new Thickness(8,0,6,4) };
        var add = new Button { Uid = "\uE710", ToolTip = "New tab (Ctrl+T)", Padding = new(10,7,4,7) };
        AutomationProperties.SetName(add, "New tab");
        add.Click += (_, _) => { FocusGroup(group); NewTab("", null); };
        DockPanel.SetDock(add, Dock.Right);
        tabs.Children.Add(add);
        tabs.Children.Add(new ScrollViewer { Content = group.Strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        DockPanel.SetDock(tabs, Dock.Top);
        group.Panel.Children.Add(tabs);
        group.Panel.Children.Add(group.Body);
        group.Panel.PreviewMouseDown += (_, _) => FocusGroup(group);
        group.Panel.GotKeyboardFocus += (_, _) => FocusGroup(group);
        Grid.SetColumn(group.Panel, column);
        Groups.Children.Add(group.Panel);
        return group;
    }

    void FocusGroup(Group group)
    {
        if (focused == group) return;
        focused = group;
        foreach (var pane in Panes) MarkTab(pane);
    }

    FileView AddPane(Group group, FileView? existing = null)
    {
        var pane = existing ?? new FileView(dock) { Host = this };
        var title = new TextBlock { Text = "This PC", MaxWidth = 145, TextTrimming = TextTrimming.CharacterEllipsis };
        var tab = new Button { Content = title, Padding = new Thickness(6,7,8,7), Uid = "\uE8B7" };
        var close = new Button { Uid = "\uE711", Padding = new Thickness(6,6,0,6), ToolTip = "Close tab (Ctrl+W)" };
        AutomationProperties.SetName(close, "Close tab");
        close.Click += (_, _) => CloseTab(group, pane);
        var pair = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,5,0), Children = { tab, close } };
        group.Strip.Children.Add(pair);
        group.Tabs.Add(pane, tab);
        tab.Click += (_, _) => ShowTab(group, pane);
        tab.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; CloseTab(group, pane); }
        };
        tab.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = DockWindow.FileMenu(tab);
            DockWindow.Add(menu, "Duplicate tab", () => { FocusGroup(group); NewTab(pane.Folder, pane.Device); });
            DockWindow.Add(menu, "Move to new window", () =>
            {
                dock.Browse(pane.Folder, pane.Device);
                CloseTab(group, pane);
            });
            DockWindow.Add(menu, "Bookmark folder", () => Bookmark(pane));
            DockWindow.Add(menu, "Close tab", () => CloseTab(group, pane));
            dock.ShowDockMenu(menu, pane.Heading.Text);
        };
        ShowTab(group, pane);
        return pane;
    }

    void MarkTab(FileView pane)
    {
        var group = left.Tabs.ContainsKey(pane) ? left : right;
        if (group == null || !group.Tabs.TryGetValue(pane, out var tab)) return;
        if (group.Current == pane) tab.SetResourceReference(BackgroundProperty, group == focused ? "DockSelected" : "DockTrack");
        else tab.ClearValue(BackgroundProperty);
    }

    internal void UpdateTab(FileView pane)
    {
        var group = left.Tabs.ContainsKey(pane) ? left : right;
        if (group == null || !group.Tabs.TryGetValue(pane, out var tab)) return;
        ((TextBlock)tab.Content).Text = pane.Heading.Text;
        tab.ToolTip = pane.Location.Text;
        AutomationProperties.SetName(tab, pane.Location.Text);
        MarkTab(pane);
    }
    void ShowTab(Group group, FileView pane)
    {
        FocusGroup(group);
        group.Body.Content = pane;
        foreach (var entry in group.Tabs.Keys) MarkTab(entry);
        group.Tabs[pane].BringIntoView();
        Dispatcher.InvokeAsync(() => { if (pane == Active && pane.IsVisible) pane.Items.Focus(); });
    }

    internal void NewTab(string? folder, Peer? peer) => AddPane(focused).Navigate(folder, peer);
    internal void Navigate(string? folder, Peer? peer = null) => Active.Navigate(folder, peer);
    internal void Refresh() { foreach (var pane in Panes.ToArray()) pane.Refresh(); }
    internal void UpdatePlaces() { foreach (var pane in Panes.ToArray()) pane.UpdatePlaces(); }

    void CloseTab(Group group, FileView pane)
    {
        if (group.Tabs.Count == 1 && right == null) { Close(); return; }
        closed.Push(LocationRef.From(pane));
        var next = group.Tabs.Keys.FirstOrDefault(p => p != pane);
        group.Strip.Children.Remove((UIElement)group.Tabs[pane].Parent);
        group.Tabs.Remove(pane);
        pane.Dispose();
        if (next != null)
        {
            if (group.Current == pane) ShowTab(group, next);
            return;
        }
        if (group == left)
        {
            foreach (var p in right!.Tabs.Keys.ToArray()) MoveLeft(p);
        }
        CollapseSplit();
    }
    void MoveLeft(FileView pane)
    {
        // Keep the control and its navigation history when merging the split.
        if (right!.Body.Content == pane) right.Body.Content = null;
        right.Strip.Children.Remove((UIElement)right.Tabs[pane].Parent);
        right.Tabs.Remove(pane);
        AddPane(left, pane);
        UpdateTab(pane);
    }
    void CollapseSplit()
    {
        Groups.Children.Remove(right!.Panel);
        right = null;
        RightWidth.Width = new(0);
        Groups.ColumnDefinitions[0].Width = new(1, GridUnitType.Star);
        Divider.Visibility = Visibility.Collapsed;
        FocusGroup(left);
    }
    internal FileView OtherPane()
    {
        if (right == null)
        {
            var source = Active;
            RightWidth.Width = new(1, GridUnitType.Star);
            Divider.Visibility = Visibility.Visible;
            right = CreateGroup(2);
            var pane = AddPane(right);
            pane.Navigate(source.Folder, source.Device);
            if (WindowState == WindowState.Normal && Width < 1050) Width = Math.Min(1180, SystemParameters.WorkArea.Width);
            return pane;
        }
        return focused == left ? right.Current : left.Current;
    }
    internal void ToggleSplit()
    {
        if (right == null) { OtherPane(); return; }
        var chosen = Active;
        foreach (var pane in right.Tabs.Keys.ToArray()) MoveLeft(pane);
        CollapseSplit();
        ShowTab(left, chosen);
    }

    void WindowKeys(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control && e.Key == Key.K) Commands(sender, e);
        else if (e.Key == Key.F3) ToggleSplit();
        else if (mods == ModifierKeys.Control && e.Key == Key.T) NewTab("", null);
        else if (mods == ModifierKeys.Control && e.Key == Key.W) CloseTab(focused, Active);
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.T) Reopen();
        else if (mods == ModifierKeys.Control && e.Key == Key.D) Bookmark(Active);
        else if (mods.HasFlag(ModifierKeys.Control) && e.Key == Key.Tab)
        {
            var panes = focused.Tabs.Keys.ToList();
            int step = mods.HasFlag(ModifierKeys.Shift) ? -1 : 1;
            ShowTab(focused, panes[(panes.IndexOf(Active) + step + panes.Count) % panes.Count]);
        }
        else if (mods == ModifierKeys.None && e.Key == Key.Tab && right != null && !Active.Query.IsKeyboardFocusWithin)
        {
            var next = focused == left ? right : left;
            ShowTab(next, next.Current);
        }
        else return;
        e.Handled = true;
    }
    void Split(object sender, RoutedEventArgs e) => ToggleSplit();
    void MinimizeFiles(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void CloseFiles(object sender, RoutedEventArgs e) => Close();
    void MaximizeFiles(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
}
