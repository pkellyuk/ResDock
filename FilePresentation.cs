using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ResDock;

internal partial class FileView
{
    readonly Stack<(string? Path, Peer? Peer)> forward = new();
    readonly ItemsPanelTemplate iconPanel;
    readonly DataTemplate iconTemplate;
    string view = "Icons";
    string FolderKey => $"{peer?.Id ?? "local"}|{path ?? "~desktop"}";
    internal void Forward(object sender, RoutedEventArgs e)
    {
        if (!forward.TryPop(out var next)) return;
        history.Push((path, peer));
        Navigate(next.Path, next.Peer, false);
    }

    IEnumerable<(string Label, string? Target)> Ancestors()
    {
        if (InBin) { yield return ("Recycle Bin", RecycleBin.Location); yield break; }
        if (path == null) { yield return ("Desktop", null); yield break; }
        if (path.Length == 0) yield break;
        var root = Path.GetPathRoot(path)!;
        yield return (root.TrimEnd('\\'), root);
        var current = root;
        foreach (var part in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            yield return (part, current);
        }
    }
    void ChooseDevice(object sender, RoutedEventArgs args)
    {
        var menu = DockWindow.FileMenu(DeviceButton);
        DockWindow.Add(menu, "This PC", () => Navigate(""));
        DockWindow.Add(menu, "Desktop", () => Navigate(null));
        foreach (var item in dock.Peers) DockWindow.Add(menu, item.Name, () => Navigate("", item));
        foreach (var part in Ancestors()) DockWindow.Add(menu, part.Label, () => Navigate(part.Target, peer));
        dock.ShowDockMenu(menu, "Locations");
    }
    void BuildTrail()
    {
        DeviceButton.Content = new TextBlock { Text = peer?.Name ?? "This PC", TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 96 };
        DeviceButton.ToolTip = Location.Text;
        Crumbs.Children.Clear();
        var count = ActualWidth switch { < 700 => 1, < 1100 => 2, _ => 4 };
        foreach (var part in Ancestors().TakeLast(count))
        {
            var button = new Button { Content = new TextBlock { Text = part.Label, MaxWidth = ActualWidth < 700 ? 82 : 120, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = part.Target, Uid = "\uE76C", Padding = new Thickness(3,6,3,6), MaxWidth = ActualWidth < 700 ? 117 : 155 };
            button.Click += (_, _) => Navigate(part.Target, peer);
            Crumbs.Children.Add(button);
        }
    }

    void EditPath(object sender, RoutedEventArgs e)
    {
        Address.Text = InBin ? "Recycle Bin" : Destination;
        Address.Visibility = Visibility.Visible;
        Address.Focus();
        Address.SelectAll();
    }
    void LeaveAddress(object sender, KeyboardFocusChangedEventArgs e) => Address.Visibility = Visibility.Collapsed;
    void GoAddress()
    {
        try
        {
            string target = Address.Text.Trim().Trim('"');
            if (peer == null && target.Equals("Recycle Bin", StringComparison.OrdinalIgnoreCase))
            { Items.Focus(); Navigate(RecycleBin.Location); return; }
            if (target.Length > 0)
            {
                if (target.Length == 2 && target[1] == ':') target += "\\";
                if (!char.IsAsciiLetter(target[0]) || !Path.IsPathFullyQualified(target))
                    throw new IOException("Enter a drive path on the selected PC.");
                target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            }
            Items.Focus();
            Navigate(target, peer);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    internal void Present(Row[] rows)
    {
        var mode = dock.Library.Views.GetValueOrDefault(FolderKey, InBin ? "Details" : "Icons");
        if (rows.Length > 1200 && mode == "Icons") mode = "Details";
        SetView(mode, false);
        Items.ItemsSource = rows;
    }
    internal void SetView(string mode, bool save = true)
    {
        if (mode == "Icons" && Items.Items.Count > 1200)
        {
            Status.Text = "Large folder · use List or Details for virtual scrolling";
            return;
        }
        view = mode;
        Items.Tag = mode == "Icons" ? "" : "compact";
        Items.ItemsPanel = mode == "Icons" ? iconPanel : (ItemsPanelTemplate)FindResource("VirtualRows");
        Items.ItemTemplate = mode == "Icons" ? iconTemplate : (DataTemplate)FindResource(mode == "Details" ? "DetailsRow" : "ListRow");
        if (path == "") Items.ItemTemplate = (DataTemplate)FindResource("DriveRow");
        SortBar.Visibility = mode == "Details" && path != "" ? Visibility.Visible : Visibility.Collapsed;
        FolderColumn.Visibility = mode == "Columns" && !InBin ? Visibility.Visible : Visibility.Collapsed;
        if (mode == "Columns" && !InBin) LoadSiblings();
        if (save)
        {
            dock.Library.Views[FolderKey] = mode;
            dock.SaveLibrary();
        }
    }

    async void LoadSiblings()
    {
        int version = revision;
        Siblings.ItemsSource = null;
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var parent = Path.GetDirectoryName(path) ?? "";
            var rows = await dock.Request(peer, new("list", parent));
            if (version == revision && view == "Columns") Siblings.ItemsSource = rows.Items!.Where(f => f.Folder).ToArray();
        }
        catch (Exception ex) { if (version == revision) Status.Text = ex.Message; }
    }
    void Sibling(object sender, SelectionChangedEventArgs e)
    {
        if (Siblings.SelectedItem is FileEntry folder) Navigate(folder.FullPath, peer);
    }

    void Sort(object sender, RoutedEventArgs e)
    {
        var field = (string)((Button)sender).Tag;
        var order = Items.Items.SortDescriptions;
        bool reverse = order.Count > 0 && order[0].PropertyName == field && order[0].Direction == ListSortDirection.Ascending;
        using (Items.Items.DeferRefresh())
        {
            order.Clear();
            order.Add(new SortDescription(field, reverse ? ListSortDirection.Descending : ListSortDirection.Ascending));
        }
    }

    void ViewMenu(object sender, RoutedEventArgs e)
    {
        var menu = DockWindow.FileMenu((Button)sender);
        foreach (string mode in new[] { "Icons", "List", "Details", "Columns" })
            DockWindow.Add(menu, (view == mode ? "✓   " : "") + mode, () => SetView(mode));
        menu.Items.Add(new Separator());
        DockWindow.Add(menu, "Inspector", () =>
        {
            Inspector.Visibility = Inspector.IsVisible ? Visibility.Collapsed : Visibility.Visible;
            UpdateInspector();
        });
        dock.ShowDockMenu(menu, "View");
    }
    void Inspect(object sender, SelectionChangedEventArgs e)
    {
        RestoreButton.IsEnabled = InBin && Items.SelectedItems.Count > 0;
        UpdateInspector();
    }
    void UpdateInspector()
    {
        if (!Inspector.IsVisible) return;
        var row = Items.SelectedItem as Row;
        InspectIcon.Content = row;
        InspectText.Text = row == null ? "Select an item" : row.Deleted != null ? DeletedDetails(row) :
            $"{row.Name}\n\n{row.Detail}\n{row.When}\n\n{peer?.Name ?? "This PC"}\n{row.File.FullPath}";
    }
}
