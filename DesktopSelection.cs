using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ResDock;

internal partial class ThisPcIcon
{
    readonly HashSet<Button> selection = [];
    readonly Stack<Link[]> removed = [];
    bool snap;
    string GridFile => Path.ChangeExtension(file, ".grid");

    internal static readonly DependencyProperty ChosenProperty =
        DependencyProperty.RegisterAttached("Chosen", typeof(bool), typeof(ThisPcIcon), new PropertyMetadata(false));
    public static bool GetChosen(DependencyObject target) => (bool)target.GetValue(ChosenProperty);
    public static void SetChosen(DependencyObject target, bool value) => target.SetValue(ChosenProperty, value);

    void Choose(Button button, bool value)
    {
        if (value) selection.Add(button);
        else selection.Remove(button);
        SetChosen(button, value);
    }
    void ClearSelection()
    {
        foreach (var button in selection.ToArray()) Choose(button, false);
    }

    void EnableSelection()
    {
        snap = File.Exists(GridFile);
        Point start = default;
        Border? outline = null;
        Button[] prior = [];
        Board.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource != Board) return;
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ClearSelection();
            if (!Board.CaptureMouse()) return;
            prior = selection.ToArray();
            start = e.GetPosition(Board);
            outline = new Border
            {
                BorderBrush = Brushes.LightSkyBlue, BorderThickness = new(1),
                Background = new SolidColorBrush(Color.FromArgb(55, 78, 164, 255)),
                CornerRadius = new(4), IsHitTestVisible = false
            };
            Panel.SetZIndex(outline, 500);
            Board.Children.Add(outline);
            e.Handled = true;
        };
        Board.PreviewMouseMove += (_, e) =>
        {
            if (outline == null || !Board.IsMouseCaptured) return;
            if (e.LeftButton != MouseButtonState.Pressed) { Board.ReleaseMouseCapture(); return; }
            var box = new Rect(start, e.GetPosition(Board));
            Canvas.SetLeft(outline, box.X);
            Canvas.SetTop(outline, box.Y);
            outline.Width = box.Width;
            outline.Height = box.Height;
            foreach (var (button, item) in links)
                Choose(button, button.IsVisible && (prior.Contains(button) || box.IntersectsWith(new Rect(item.X, item.Y, button.Width, button.Height))));
        };
        Board.PreviewMouseLeftButtonUp += (_, _) => { if (Board.IsMouseCaptured) Board.ReleaseMouseCapture(); };
        Board.LostMouseCapture += (_, _) =>
        {
            if (outline == null || Board.IsMouseCaptured) return;
            Board.Children.Remove(outline);
            outline = null;
        };
    }

    internal static Point Snap(Point p) => new(10 + 104 * Math.Round((p.X - 10) / 104), 10 + 102 * Math.Round((p.Y - 10) / 102));
    void ToggleGrid()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (!snap) File.WriteAllText(GridFile, "on");
        else File.Delete(GridFile);
        snap = !snap;
        if (!snap) return;
        foreach (var (button, item) in links.ToArray()) Position(button, Snap(new Point(item.X, item.Y)));
        Save();
    }

    internal void RemoveShortcuts(IEnumerable<Button> buttons)
    {
        var targets = buttons.Where(b => links.ContainsKey(b) && b != OpenDrives && b.Tag == null).ToArray();
        if (targets.Length == 0) return;
        removed.Push(targets.Select(b => links[b]).ToArray());
        foreach (var b in targets)
        {
            Choose(b, false);
            links.Remove(b);
            Board.Children.Remove(b);
        }
        Save();
    }
    internal void UndoRemoval()
    {
        if (!removed.TryPop(out var batch)) return;
        foreach (var item in batch) AddLink(item);
        Save();
    }

    void RenameShortcut(Button button)
    {
        var item = links[button];
        var name = Microsoft.VisualBasic.Interaction.InputBox("Shortcut name", "Rename shortcut", item.Label).Trim();
        if (name.Length == 0) return;
        links[button] = item with { Label = name };
        ((TextBlock)((StackPanel)button.Content).Children[1]).Text = name;
        AutomationProperties.SetName(button, name);
        Save();
    }

    void MoveIcons(Button button)
    {
        Point start = default;
        Dictionary<Button, Point> originals = [];
        bool moved = false, released = false, toggle = false;
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(Board);
            moved = released = false;
            toggle = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (toggle) { Choose(button, !selection.Contains(button)); return; }
            if (!selection.Contains(button)) { ClearSelection(); Choose(button, true); }
            originals = selection.ToDictionary(b => b, b => new Point(links[b].X, links[b].Y));
        };
        button.PreviewMouseMove += (_, e) =>
        {
            if (toggle || !button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed || !originals.ContainsKey(button)) return;
            var delta = e.GetPosition(Board) - start;
            if (!moved && delta.Length < SystemParameters.MinimumHorizontalDragDistance) return;
            moved = true;
            foreach (var (b, p) in originals)
            {
                if (!links.ContainsKey(b)) continue;
                Panel.SetZIndex(b, 100);
                Position(b, p + delta);
            }
        };
        button.PreviewMouseLeftButtonUp += (_, _) => released = true;
        button.LostMouseCapture += (_, _) =>
        {
            if (!moved) return;
            var point = Mouse.GetPosition(Board);
            if (released && dock.AtPointer() is { } other && other != this &&
                originals.Keys.All(b => b != OpenDrives && b.Tag == null && links.ContainsKey(b)))
            {
                foreach (var (b, p) in originals) { Panel.SetZIndex(b, 0); Position(b, p); }
                Run(() =>
                {
                    var dest = other.PointFromScreen(Desktop.Pointer());
                    foreach (var (b, p) in originals)
                    {
                        var location = other.FreeSpot(dest + (p - start));
                        other.AddLink(links[b] with { X = location.X, Y = location.Y });
                    }
                    other.Save();
                    RemoveShortcuts(originals.Keys);
                });
                return;
            }
            var target = TargetAt(point, button);
            bool copy = target != null && !originals.ContainsKey(target) && originals.Keys.All(b => b != OpenDrives && b.Tag == null);
            var portal = Portals.LastOrDefault(p => new Rect(p.Layout.X, p.Layout.Y, p.Width, p.Height).Contains(point));
            bool intoPortal = portal != null && originals.Keys.All(b => b != OpenDrives && b.Tag == null);
            foreach (var (b, p) in originals)
            {
                if (!links.TryGetValue(b, out var link)) continue;
                Panel.SetZIndex(b, 0);
                if (!released || copy || intoPortal) Position(b, p);
                else if (snap) Position(b, Snap(new Point(link.X, link.Y)));
            }
            if (!released) return;
            var paths = originals.Keys.Where(links.ContainsKey).Select(b => links[b].Path).ToArray();
            if (intoPortal) portal!.CopyInto(paths);
            else if (copy) CopyTo(target!, paths);
            else Run(Save);
        };
        button.Click += (_, _) =>
        {
            if (moved || toggle) return;
            ClearSelection();
            Choose(button, true);
            Open(button);
        };
    }
}
