using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ResDock;

internal static class WorkspaceGrid
{
    internal static void Draw(DrawingContext dc, Rect world, Pen major, Pen minor)
    {
        for (int i = 1; i < 16; i++)
        {
            double x = world.Left + i * world.Width / 16;
            double y = world.Top + i * world.Height / 16;
            var pen = i % 4 == 0 ? major : minor;
            dc.DrawLine(pen, new(x, world.Top), new(x, world.Bottom));
            dc.DrawLine(pen, new(world.Left, y), new(world.Right, y));
        }
    }

    internal static Brush DesktopBrush(Size size, Point center, double dpi)
    {
        var world = new Rect(size.Width / 2 - center.X / dpi, size.Height / 2 - center.Y / dpi,
            WorkspaceCamera.World.Width / dpi, WorkspaceCamera.World.Height / dpi);
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            // Keep empty space hit-testable for desktop clicks, drops and wheel events.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(size));
            var shadow = new Pen(new SolidColorBrush(Color.FromArgb(85, 8, 15, 25)), 3 / dpi);
            Draw(dc, world, shadow, shadow);
            Draw(dc, world, new Pen(new SolidColorBrush(Color.FromArgb(155, 125, 225, 209)), 1.5 / dpi),
                new Pen(new SolidColorBrush(Color.FromArgb(105, 216, 235, 255)), 1 / dpi));
        }
        var brush = new DrawingBrush(drawing) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size) };
        brush.Freeze();
        return brush;
    }
}

// The scene is viewport-sized at every zoom. Native previews supply the actual
// window content and the WPF surface draws the grid, frames and fallback labels.
internal sealed class WorkspaceSurface : FrameworkElement
{
    static Brush Paint(string value)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(value)!;
        brush.Freeze();
        return brush;
    }
    static readonly Brush outside = Paint("#080F19"), background = Paint("#162335"),
        faint = Paint("#2A3C52"), grid = Paint("#3D536D"), ink = Paint("#91A9C5"),
        mint = Paint("#7DE1D1"), card = Paint("#293C54"), shade = Paint("#3259C9B8");
    static readonly Typeface face = new("Segoe UI Variable Text");
    internal readonly List<WorkspaceCard> Cards = [];
    WorkspaceCamera? camera;
    WorkspaceCard? selected;
    nint target;

    internal void Initialize(WorkspaceCamera model, List<ZoomWorkspace.Tile> tiles, nint handle)
    {
        camera = model;
        target = handle;
        // EnumWindows is front to back. Draw and register back to front.
        foreach (var tile in tiles.AsEnumerable().Reverse())
        {
            var item = new WorkspaceCard(tile);
            item.Register(target);
            Cards.Add(item);
        }
    }
    internal void Release()
    {
        foreach (var item in Cards) item.Release();
        Cards.Clear();
        selected = null;
        camera = null;
    }
    internal void Select(WorkspaceCard item)
    {
        selected = item;
        if (Cards[^1] == item) return;
        Cards.Remove(item);
        Cards.Add(item);
        item.Register(target);
    }
    internal WorkspaceCard? Hit(Point p) => camera == null ? null :
        Cards.LastOrDefault(c => c.Tile.Bounds.Contains(camera.WorldAt(p)));

    internal void Update()
    {
        if (camera == null) return;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var origin = TranslatePoint(default, Window.GetWindow(this));
        var clip = new Rect(RenderSize);
        foreach (var item in Cards) item.Draw(camera.Project(item.Tile.Bounds), clip, origin, dpi);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(outside, null, new Rect(RenderSize));
        if (camera == null) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Text(string value, Point p, double size, Brush brush, double width)
        {
            if (width < 15) return;
            var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, dpi)
                { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(text, p);
        }
        var world = camera.Project(new Rect(WorkspaceCamera.World));
        dc.DrawRectangle(background, new Pen(grid, 1), world);
        var major = new Pen(grid, 1);
        var minor = new Pen(faint, 1);
        WorkspaceGrid.Draw(dc, world, major, minor);
        for (int i = 0; i < 16; i++)
        {
            var p = new Point(world.Left + i % 4 * world.Width / 4 + 12, world.Top + i / 4 * world.Height / 4 + 9);
            if (p.X < -30 || p.X > ActualWidth || p.Y < -30 || p.Y > ActualHeight) continue;
            Text($"{(char)('A' + i % 4)}{i / 4 + 1}", p, 12, ink, 40);
        }
        var frame = camera.Project(camera.Frame);
        dc.DrawRectangle(shade, new Pen(mint, 1.5) { DashStyle = DashStyles.Dash }, frame);
        Text("100%  ·  WORK AREA", new(frame.Left + 8, frame.Top - 20), 11, mint, frame.Width);
        foreach (var item in Cards)
        {
            var r = camera.Project(item.Tile.Bounds);
            if (!r.IntersectsWith(new Rect(RenderSize))) continue;
            bool active = selected == item;
            dc.DrawRoundedRectangle(card, new Pen(active ? mint : ink, active ? 3 : 1), r, 5, 5);
            if (r.Height >= 21) Text(item.Tile.App.Title, new(r.X + 9, r.Y + 4), 12, active ? mint : Brushes.White, r.Width - 18);
            if (!item.Live && r.Height > 62)
                Text("Preview unavailable", new(r.X + 9, r.Y + 32), 12, ink, r.Width - 18);
        }
        if (Cards.Count == 0)
            Text("No open windows on this display", new(camera.Middle.X - 116, camera.Middle.Y - 10), 15, mint, 260);
    }
}
