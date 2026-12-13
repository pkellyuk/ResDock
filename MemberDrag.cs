using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ResDock;

public partial class DockWindow
{
    void EnableMemberDrag(GroupPopup menu, Button button, Tile member, Func<Tile> owner, Action<Tile> setOwner)
    {
        Point start = default;
        button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(menu);
        button.PreviewMouseMove += (_, e) =>
        {
            if (!button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(menu) - start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            StartMemberDrag(menu, button, member, owner(), setOwner);
        };
    }

    internal (int index, Tile? target, int side) MemberDestination(GroupPopup menu, Tile owner, Point cursor)
    {
        var grid = menu.Icons;
        var viewport = menu.MemberScroll;
        if (new Rect(viewport.RenderSize).Contains(viewport.PointFromScreen(cursor)))
        {
            var p = grid.PointFromScreen(cursor);
            if (new Rect(grid.RenderSize).Contains(p))
            {
                int column = Math.Min(grid.Columns - 1, (int)(p.X * grid.Columns / grid.ActualWidth));
                int rows = (grid.Children.Count + grid.Columns - 1) / grid.Columns;
                int row = (int)(p.Y * rows / grid.ActualHeight);
                return (Math.Min(row * grid.Columns + column, grid.Children.Count - 1), null, 0);
            }
        }
        var point = Strip.PointFromScreen(cursor);
        var (target, side) = Destination(point);
        if (target == owner && side == 0) return (-1, null, 0);
        // Ordinary icons are insertion anchors. Only existing folders accept transfers.
        if (target != null && target.Members.Length == 1)
            (target, side) = Insertion(point.X);
        return (-1, target, side);
    }

    internal bool StartMemberDrag(GroupPopup menu, Button button, Tile member, Tile owner, Action<Tile> setOwner)
    {
        var grid = menu.Icons;
        int from = grid.Children.IndexOf(button);
        if (from < 0 || !grid.CaptureMouse()) return false;
        // The group and dock are separate HWNDs. Keep the preview above both,
        // but leave capture on the grid so a release can never launch the app.
        var image = new Popup
        {
            PlacementTarget = menu, Placement = PlacementMode.RelativePoint,
            AllowsTransparency = true, StaysOpen = true, IsHitTestVisible = false,
            Child = new Border { Child = member.Mini(40), Opacity = .88,
                IsHitTestVisible = false }
        };
        var scroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        Button? highlight = null;
        button.Opacity = .3;
        ToolTipService.SetIsEnabled(button, false);
        grid.PreviewMouseMove += Track;
        grid.PreviewMouseLeftButtonUp += Release;
        grid.LostMouseCapture += Cancel;
        menu.Closed += Cancel;
        menu.DragCancel = Stop;
        scroll.Tick += Scroll;
        scroll.Start();
        Preview();
        image.IsOpen = true;
        return true;

        void Preview()
        {
            var cursor = Desktop.Pointer();
            var p = menu.PointFromScreen(cursor);
            image.HorizontalOffset = p.X - 20;
            image.VerticalOffset = p.Y - 30;
            var (index, target, side) = MemberDestination(menu, owner, cursor);
            var next = index >= 0 && index != from ? (Button)grid.Children[index] : null;
            if (next != highlight)
            {
                highlight?.ClearValue(Control.BackgroundProperty);
                highlight = next;
                highlight?.SetResourceReference(Control.BackgroundProperty, "DockSelected");
            }
            ShowMarker(target, side);
        }

        void Track(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed) Preview();
            else Stop();
        }

        void Scroll(object? sender, EventArgs e)
        {
            var cursor = Desktop.Pointer();
            var viewport = menu.MemberScroll;
            var viewer = new Rect(viewport.RenderSize).Contains(viewport.PointFromScreen(cursor)) ? viewport : Strip;
            var p = viewer.PointFromScreen(cursor);
            if (!new Rect(viewer.RenderSize).Contains(p)) return;
            if (viewer == viewport)
            {
                if (p.Y < 12) viewer.ScrollToVerticalOffset(viewer.VerticalOffset - 12);
                else if (p.Y > viewer.ActualHeight - 12) viewer.ScrollToVerticalOffset(viewer.VerticalOffset + 12);
                else return;
            }
            else
            {
                if (p.X < 10) Strip.ScrollToHorizontalOffset(Strip.HorizontalOffset - 12);
                else if (p.X > Strip.ActualWidth - 10) Strip.ScrollToHorizontalOffset(Strip.HorizontalOffset + 12);
                else return;
            }
            viewer.UpdateLayout();
            Preview();
        }

        void Release(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var (index, target, side) = MemberDestination(menu, owner, Desktop.Pointer());
            Stop();
            if (index >= 0 && index != from)
            {
                var next = ReorderMember(owner, from, index);
                if (next == null) return;
                setOwner(next);
                grid.Children.RemoveAt(from);
                grid.Children.Insert(index, button);
            }
            else if (target != null)
            {
                menu.Close();
                TransferMember(owner, member, target, side);
            }
        }

        void Cancel(object? sender, EventArgs e) => Stop();

        void Stop()
        {
            scroll.Stop();
            grid.PreviewMouseMove -= Track;
            grid.PreviewMouseLeftButtonUp -= Release;
            grid.LostMouseCapture -= Cancel;
            menu.Closed -= Cancel;
            menu.DragCancel = null;
            if (grid.IsMouseCaptured) grid.ReleaseMouseCapture();
            image.IsOpen = false;
            highlight?.ClearValue(Control.BackgroundProperty);
            DragLayer.Children.Remove(marker);
            button.Opacity = 1;
            ToolTipService.SetIsEnabled(button, true);
        }
    }

    internal Tile? ReorderMember(Tile owner, int from, int to)
    {
        var blocks = CurrentBlocks();
        int index = blocks.IndexOf(owner.Members);
        if (index < 0) return null;
        var list = owner.Members.ToList();
        list.RemoveAt(from);
        list.Insert(to, owner.Members[from]);
        blocks[index] = list.ToArray();
        return SaveBlocks(blocks) ? list[0] : null;
    }

    internal void TransferMember(Tile owner, Tile member, Tile target, int side)
    {
        var blocks = CurrentBlocks();
        int source = blocks.IndexOf(owner.Members), dest = blocks.IndexOf(target.Members);
        if (source < 0 || dest < 0 || !owner.Members.Contains(member) || (source == dest && side == 0)) return;
        blocks[source] = owner.Members.Where(t => t != member).ToArray();
        if (side == 0) blocks[dest] = [..target.Members, member];
        else blocks.Insert(dest + (side > 0 ? 1 : 0), [member]);
        SaveBlocks(blocks);
    }
}
