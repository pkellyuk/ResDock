using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ResDock;

public partial class DockWindow
{
    Tile? dragging;
    Point press;
    readonly DispatcherTimer edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(65) };
    readonly Border marker = new() { CornerRadius = new(12), BorderThickness = new(2) };
    readonly Image ghost = new() { Width = 52, Height = 52, Stretch = Stretch.Uniform };

    void EnableDrag(Tile tile)
    {
        tile.PreviewMouseLeftButtonDown += (_, e) => press = e.GetPosition(Strip);
        tile.PreviewMouseMove += (_, e) =>
        {
            if (dragging != null || !tile.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(Strip) - press;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (BeginDrag(tile)) TrackDrag(Apps, e);
        };
    }

    double priorOpacity;
    internal bool BeginDrag(Tile tile)
    {
        var visual = (FrameworkElement)tile.Content;
        if (visual.ActualWidth <= 0 || visual.ActualHeight <= 0) return false;
        var dpi = VisualTreeHelper.GetDpi(visual);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(visual.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var preview = new DrawingVisual();
        using (var dc = preview.RenderOpen())
            dc.DrawRectangle(new VisualBrush(visual), null, new Rect(visual.RenderSize));
        bitmap.Render(preview);
        // Transfer capture away from Button so releasing cannot also launch it.
        if (!Apps.CaptureMouse()) return false;
        dragging = tile;
        priorOpacity = tile.Opacity;
        tile.Opacity = .25;
        ToolTipService.SetIsEnabled(tile, false);
        ghost.Source = bitmap;
        marker.SetResourceReference(Border.BorderBrushProperty, "DockAccent");
        DragLayer.Children.Add(marker);
        DragLayer.Children.Add(ghost);
        if (Strip.ScrollableWidth > 0)
        {
            edgeScroll.Tick += ScrollDrag;
            edgeScroll.Start();
        }
        Apps.PreviewMouseMove += TrackDrag;
        Apps.PreviewMouseLeftButtonUp += FinishDrag;
        Apps.LostMouseCapture += CancelDrag;
        return true;
    }

    internal (Tile? target, int side) Destination(Point p)
    {
        if (p.Y < 0 || p.Y > Strip.ActualHeight || p.X < -5 || p.X > Strip.ActualWidth + 5) return default;
        var x = Math.Clamp(p.X, 0, Math.Max(0, Strip.ActualWidth - .1)) + Strip.HorizontalOffset;
        foreach (Tile tile in Apps.Children)
        {
            double fraction = (x - tile.TranslatePoint(new(), Apps).X) / tile.ActualWidth;
            if (fraction < 0 || fraction >= 1) continue;
            if (tile == dragging) return default;
            return (tile, fraction < .26 ? -1 : fraction > .74 ? 1 : 0);
        }
        return default;
    }

    void TrackDrag(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        UpdatePreview();
    }

    void ScrollDrag(object? sender, EventArgs e)
    {
        var p = Mouse.GetPosition(Strip);
        if (p.Y < 0 || p.Y > Strip.ActualHeight || p.X < -5 || p.X > Strip.ActualWidth + 5) return;
        int direction = p.X < 10 ? -1 : p.X > Strip.ActualWidth - 10 ? 1 : 0;
        if (direction == 0) return;
        Strip.ScrollToHorizontalOffset(Strip.HorizontalOffset + direction * 12);
        Strip.UpdateLayout();
        UpdatePreview();
    }

    void UpdatePreview()
    {
        var point = Mouse.GetPosition(DragLayer);
        Canvas.SetLeft(ghost, point.X - 26);
        Canvas.SetTop(ghost, Math.Clamp(point.Y - 43, -12, 8));
        var (target, side) = Destination(Mouse.GetPosition(Strip));
        ghost.Opacity = target != null && side == 0 ? .8 : 1;
        ShowMarker(target, side);
    }

    void ShowMarker(Tile? target, int side)
    {
        marker.Visibility = target == null ? Visibility.Hidden : Visibility.Visible;
        if (target == null) return;
        if (!DragLayer.Children.Contains(marker))
        {
            marker.SetResourceReference(Border.BorderBrushProperty, "DockAccent");
            DragLayer.Children.Add(marker);
        }
        var origin = target.TranslatePoint(new(), DragLayer);
        marker.Width = side == 0 ? target.ActualWidth - 4 : 4;
        marker.Height = target.ActualHeight - 6;
        Canvas.SetLeft(marker, origin.X + (side + 1) * target.ActualWidth / 2 - marker.Width / 2);
        Canvas.SetTop(marker, origin.Y + 3);
    }

    void FinishDrag(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var source = dragging;
        var (target, side) = Destination(e.GetPosition(Strip));
        EndDrag();
        if (source != null && target != null) Move(source, target, side);
    }

    void CancelDrag(object sender, MouseEventArgs e) => EndDrag();

    void EndDrag()
    {
        edgeScroll.Stop();
        edgeScroll.Tick -= ScrollDrag;
        Apps.PreviewMouseMove -= TrackDrag;
        Apps.PreviewMouseLeftButtonUp -= FinishDrag;
        Apps.LostMouseCapture -= CancelDrag;
        if (Apps.IsMouseCaptured) Apps.ReleaseMouseCapture();
        DragLayer.Children.Clear();
        ghost.Source = null;
        if (dragging != null)
        {
            ToolTipService.SetIsEnabled(dragging, true);
            dragging.Opacity = priorOpacity;
            dragging = null;
        }
    }
}
