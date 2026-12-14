using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ResDock;

internal partial class ThisPcIcon
{
    readonly List<Button> stacks = [];
    string stackMode = "";
    string StackFile => Path.ChangeExtension(file, ".stacks");
    internal void StackBy(string mode)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(StackFile, mode);
        stackMode = mode;
        BuildStacks();
    }

    static string Category(string path, bool date)
    {
        if (date)
        {
            try
            {
                var days = (DateTime.Today - File.GetLastWriteTime(path).Date).TotalDays;
                return days switch { <= 0 => "Today", 1 => "Yesterday", <= 7 => "Last week", <= 30 => "Last month", _ => "Older" };
            }
            catch (Exception) { return "Unknown date"; }
        }
        if (Directory.Exists(path)) return "Folders";
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" or ".gif" => "Pictures",
            ".mp4" or ".mov" or ".mkv" or ".avi" => "Videos",
            ".wav" or ".mp3" or ".flac" => "Music",
            ".exe" or ".lnk" or ".url" => "Applications",
            ".zip" or ".7z" or ".rar" => "Archives",
            ".docx" or ".txt" or ".md" or ".xlsx" or ".pdf" or ".pptx" => "Documents",
            _ => "Other"
        };
    }
    internal void BuildStacks()
    {
        foreach (var stack in stacks) Board.Children.Remove(stack);
        stacks.Clear();
        bool enabled = stackMode is "type" or "date";
        var shortcuts = links.Keys.Where(IsShortcut).ToArray();
        foreach (var button in shortcuts) button.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        if (!enabled) return;
        ClearSelection();
        foreach (var group in shortcuts.GroupBy(b => Category(links[b].Path, stackMode == "date")))
        {
            var members = group.ToArray();
            var art = new Grid { Width = 64, Height = 49 };
            for (int i = 0; i < 3; i++)
                art.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb((byte)(50 + 28 * i), (byte)(105 + 30 * i), (byte)(170 + 28 * i))),
                    BorderBrush = Brushes.WhiteSmoke, BorderThickness = new(1), CornerRadius = new(6),
                    Width = 46, Height = 35, RenderTransform = new TranslateTransform(5 * i - 5, 5 * i - 5)
                });
            art.Children.Add(new TextBlock { Text = members.Length.ToString(), FontWeight = FontWeights.Bold, FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White, Margin = new(10,10,0,0) });
            var stack = new Button { Content = new StackPanel { Style = (Style)FindResource("Shadow"),
                Children = { art, new TextBlock { Text = group.Key, Style = (Style)FindResource("Caption") } } } };
            stack.Click += (_, _) => ChooseShortcut(group.Key, members);
            double x = 10, y = 10;
            for (int i = 0; i <= links.Count + stacks.Count; i++)
            {
                if (!links.Keys.Concat(stacks).Any(b => b.Visibility == Visibility.Visible &&
                    Math.Abs(Canvas.GetLeft(b) - x) < 100 && Math.Abs(Canvas.GetTop(b) - y) < 98)) break;
                y += 102;
                if (y + 100 > Height) { y = 10; x += 104; }
            }
            Canvas.SetLeft(stack, x);
            Canvas.SetTop(stack, y);
            stacks.Add(stack);
            Board.Children.Add(stack);
        }
    }

    // Keyboard input belongs to this small picker, never to the background overlay.
    internal void ChooseShortcut(string title, IEnumerable<Button> buttons)
    {
        var list = new ListBox { BorderThickness = new(0), FontSize = 15, Background = Brushes.Transparent };
        list.SetResourceReference(ForegroundProperty, "DockText");
        foreach (var button in buttons.Where(links.ContainsKey).OrderBy(b => links[b].Label))
            list.Items.Add(new ListBoxItem { Content = links[button].Label, Tag = button, Padding = new(10,7,10,7), Cursor = Cursors.Hand });
        var shell = new DockPanel { Margin = new(14) };
        var heading = new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new(10,0,0,10) };
        DockPanel.SetDock(heading, Dock.Top);
        shell.Children.Add(heading);
        var footer = new TextBlock { Text = "Enter   Open      F2   Rename      Del   Remove shortcut", Margin = new(8,10,0,0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        shell.Children.Add(footer);
        shell.Children.Add(list);
        var window = new Window { Title = title, Content = shell, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = 420, Height = 430, FontFamily = new FontFamily("Segoe UI Variable Text") };
        window.SetResourceReference(BackgroundProperty, "DockPopup");
        window.SetResourceReference(ForegroundProperty, "DockText");
        void Execute(Key key)
        {
            if (key == Key.Escape) { window.Close(); return; }
            if (list.SelectedItem is not ListBoxItem { Tag: Button button } || !links.ContainsKey(button)) return;
            if (key != Key.Enter && !IsShortcut(button)) return;
            window.Close();
            Run(() =>
            {
                if (key == Key.Enter) Open(button);
                else if (key == Key.Delete) RemoveShortcuts([button]);
                else if (key == Key.F2) RenameShortcut(button);
            });
        }
        ListBoxItem? pressed = null;
        ListBoxItem? ItemAt(MouseButtonEventArgs e) =>
            list.InputHitTest(e.GetPosition(list)) is DependencyObject hit
                ? ItemsControl.ContainerFromElement(list, hit) as ListBoxItem : null;
        list.PreviewMouseLeftButtonDown += (_, e) =>
            pressed = e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None ? ItemAt(e) : null;
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            var item = pressed;
            pressed = null;
            if (item != null && item.IsSelected && Keyboard.Modifiers == ModifierKeys.None && item == ItemAt(e))
                list.Dispatcher.InvokeAsync(() => { if (window.IsVisible && item.IsSelected) Execute(Key.Enter); });
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape or Key.Delete or Key.F2) { e.Handled = true; Execute(e.Key); }
        };
        Closed += ClosePicker;
        void ClosePicker(object? sender, EventArgs e) => window.Close();
        window.Closed += (_, _) => Closed -= ClosePicker;
        window.Show();
        if (list.Items.Count > 0) { list.SelectedIndex = 0; ((ListBoxItem)list.Items[0]).Focus(); }
    }
}
