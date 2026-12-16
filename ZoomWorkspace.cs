using System.Windows;

namespace ResDock;

// World coordinates are physical pixels. Only the viewport uses WPF units.
internal sealed class WorkspaceCamera(Size screen, Point center)
{
    internal static readonly Size World = new(15360, 8640);
    internal Size Screen => screen;
    internal Point Center { get; private set; } = center;
    internal Point WorkCenter { get; private set; } = center;
    internal double Zoom { get; private set; } = 1;
    internal double Minimum => Math.Min(1, Math.Min(screen.Width / World.Width, screen.Height / World.Height));
    internal Size Canvas { get; set; }
    internal Point Middle => new(Canvas.Width / 2, Canvas.Height / 2);
    internal double Scale => Zoom * Math.Min(Canvas.Width / screen.Width, Canvas.Height / screen.Height);
    internal Rect Frame => new(WorkCenter.X - screen.Width / 2, WorkCenter.Y - screen.Height / 2, screen.Width, screen.Height);
    internal Point WorldAt(Point p) => Center + (p - Middle) / Scale;
    internal Point Project(Point p) => Middle + (p - Center) * Scale;
    internal Rect Project(Rect r) => new(Project(r.TopLeft), Project(r.BottomRight));

    internal void CenterOn(Point p) => Center = ClampCenter(p, Zoom);
    internal void AimAt(Point p) => WorkCenter = ClampCenter(p, 1);
    Point ClampCenter(Point p, double zoom)
    {
        double x = Math.Min(World.Width, screen.Width / zoom) / 2;
        double y = Math.Min(World.Height, screen.Height / zoom) / 2;
        return new(Math.Clamp(p.X, x, World.Width - x), Math.Clamp(p.Y, y, World.Height - y));
    }
    internal void ZoomAt(double zoom, Point pointer)
    {
        var anchor = WorldAt(pointer);
        Zoom = Math.Clamp(zoom, Minimum, 1);
        CenterOn(anchor - (pointer - Middle) / Scale);
    }
    internal void Pan(Vector delta) => CenterOn(Center + delta / Scale);

    internal static Vector Edge(Point pointer, Size bounds, int percent = 130)
    {
        static double Speed(double p, double extent)
        {
            const double band = 38;
            double depth = Math.Clamp(1 - Math.Min(p, extent - p) / band, 0, 1);
            return Math.Sign(p - extent / 2) * depth * depth * 1050;
        }
        return new Vector(Speed(pointer.X, bounds.Width), Speed(pointer.Y, bounds.Height)) * (percent / 100d);
    }
    internal static Rect Move(Rect rect, Vector delta)
    {
        rect.X = Math.Clamp(rect.X + delta.X, 0, World.Width - rect.Width);
        rect.Y = Math.Clamp(rect.Y + delta.Y, 0, World.Height - rect.Height);
        return rect;
    }
}

static partial class Desktop
{
    [System.Runtime.InteropServices.DllImport("user32")]
    static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);

    internal static void KeepSourcesRendering(nint overview)
    {
        // An opaque fullscreen surface can cause browsers to suspend rendering.
        // Use constant alpha on our own HWND, keeping the standard DWM target.
        const int exStyle = -20, layered = 0x80000;
        int original = GetWindowLongW(overview, exStyle);
        SetWindowLongW(overview, exStyle, original | layered);
        if (!SetLayeredWindowAttributes(overview, 0, 254, 2))
            SetWindowLongW(overview, exStyle, original);
    }

    internal static bool Minimized(AppWindow app) => IsIconic(app.Handle);
    internal static bool Maximized(AppWindow app) => IsZoomed(app.Handle);
    internal static bool WorkspaceEligible(AppWindow app) => StillOwned(app) && Shell.IsWindowVisible(app.Handle)
        && (GetWindowLongW(app.Handle, -20) & 0x08000088) == 0 // skip tools, topmost and nonactivating windows
        && (GetWindowLongW(app.Handle, -16) & 0x20000) != 0 // don't move dialogs without a minimize box
        && (DwmGetWindowAttribute(app.Handle, 14, out int cloak, 4) != 0 || cloak == 0);
    internal static bool Park(AppWindow app) => StillOwned(app) && ShowWindowAsync(app.Handle, 7); // SW_SHOWMINNOACTIVE
    internal static bool PreviewRestore(AppWindow app) =>
        StillOwned(app) && Minimized(app) && ShowWindowAsync(app.Handle, 4); // SW_SHOWNOACTIVATE
    internal static void PlaceBehindPreview(AppWindow app, nint overview)
    {
        if (StillOwned(app))
            SetWindowPos(app.Handle, overview, 0, 0, 0, 0, 0x4213); // async, preserve position, size, owner and focus
    }
    internal static void Unpark(AppWindow app, bool maximized)
    {
        if (StillOwned(app) && (Minimized(app) || maximized && !Maximized(app))) ShowWindowAsync(app.Handle, maximized ? 3 : 4);
    }
    internal static void MoveOnScreen(AppWindow app, int x, int y)
    {
        // Preserve size, stacking and activation. Never wait on another app's input thread.
        if (StillOwned(app)) SetWindowPos(app.Handle, 0, x, y, 0, 0, 0x4015);
    }
}

internal sealed class ZoomWorkspace(Desktop.Display display)
{
    internal sealed record Tile(AppWindow App, Rect Bounds, bool Maximized)
    {
        internal Point Center => new(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2);
    }

    internal Desktop.Display Display => display;
    internal Size Screen => new(display.Work.Right - display.Work.Left, display.Work.Bottom - display.Work.Top);
    internal static readonly Point Home = new(7680, 4320);
    internal Point Center { get; private set; } = Home;
    readonly Dictionary<nint, Tile> parked = [];
    readonly Dictionary<nint, (Tile Tile, Point Position)> placed = [];
    internal int ParkedCount => parked.Count;

    internal List<Tile> Snapshot(IEnumerable<AppWindow> windows)
    {
        List<Tile> result = [];
        var origin = Center - new Vector(Screen.Width / 2, Screen.Height / 2);
        foreach (var app in windows)
        {
            if (!Desktop.WorkspaceEligible(app)) continue;
            if (Desktop.Minimized(app))
            {
                if (parked.TryGetValue(app.Handle, out var saved) && saved.App.Pid == app.Pid)
                    result.Add(saved with { App = app });
                continue;
            }
            // A manual restore (including Alt+Tab) brings the app to the current view.
            parked.Remove(app.Handle);
            if (Desktop.Area(Desktop.MonitorOf(app.Handle))?.Screen != display.Screen ||
                Desktop.WindowBounds(app.Handle) is not { } r || r.Right <= r.Left || r.Bottom <= r.Top) continue;
            bool max = Desktop.Maximized(app);
            // Native windows are kept reachable at viewport edges. Preserve their
            // virtual coordinates unless the user moved or resized one at 100%.
            if (placed.TryGetValue(app.Handle, out var prior) && prior.Tile.App.Pid == app.Pid &&
                prior.Tile.Maximized == max && (max || (prior.Position == new Point(r.Left, r.Top) &&
                prior.Tile.Bounds.Size == new Size(r.Right - r.Left, r.Bottom - r.Top))))
            {
                result.Add(prior.Tile with { App = app });
                continue;
            }
            var bounds = max ? new Rect(origin, Screen) : new Rect(origin.X + r.Left - display.Work.Left,
                origin.Y + r.Top - display.Work.Top, Math.Min(Screen.Width, r.Right - r.Left), Math.Min(Screen.Height, r.Bottom - r.Top));
            result.Add(new(app, WorkspaceCamera.Move(bounds, default), max));
        }
        foreach (var item in parked.Values.ToArray())
            if (!Desktop.StillOwned(item.App)) parked.Remove(item.App.Handle);
        return result;
    }

    internal bool WakeForPreview(AppWindow app) =>
        parked.TryGetValue(app.Handle, out var tile) && tile.App.Pid == app.Pid && Desktop.PreviewRestore(app);

    // Commit virtual positions only after zooming back in.
    internal void Apply(Point center, IEnumerable<Tile> tiles)
    {
        var frame = new Rect(center.X - Screen.Width / 2, center.Y - Screen.Height / 2, Screen.Width, Screen.Height);
        placed.Clear();
        foreach (var tile in tiles)
        {
            var app = tile.App;
            if (!Desktop.WorkspaceEligible(app)) continue;
            bool saved = parked.TryGetValue(app.Handle, out var old) && old.App.Pid == app.Pid;
            if (Desktop.Minimized(app) && !saved) continue;
            if (!saved && Desktop.Area(Desktop.MonitorOf(app.Handle))?.Screen != display.Screen) continue;
            if (!frame.Contains(tile.Center))
            {
                if (Desktop.Park(app) || saved) parked[app.Handle] = tile;
                continue;
            }
            parked.Remove(app.Handle);
            if (saved) Desktop.Unpark(app, tile.Maximized);
            if (tile.Maximized) { placed[app.Handle] = (tile, default); continue; }
            var p = tile.Bounds.TopLeft - frame.TopLeft;
            var x = Math.Clamp(p.X, 0, Screen.Width - tile.Bounds.Width);
            var y = Math.Clamp(p.Y, 0, Screen.Height - tile.Bounds.Height);
            int left = display.Work.Left + (int)Math.Round(x), top = display.Work.Top + (int)Math.Round(y);
            placed[app.Handle] = (tile, new(left, top));
            if (saved || Desktop.WindowBounds(app.Handle) is not { } r || r.Left != left || r.Top != top)
                Desktop.MoveOnScreen(app, left, top);
        }
        Center = center;
    }

    internal void Reset()
    {
        foreach (var tile in parked.Values) Desktop.Unpark(tile.App, tile.Maximized);
        parked.Clear();
        placed.Clear();
        Center = Home;
    }
}

internal sealed partial class FileSession
{
    ZoomWorkspace? workspace;
    WorkspaceView? workspaceView;
    internal bool ZoomEnabled => enabled.DesktopOverlay && enabled.ZoomDesktop;
    internal Point? GridCenter => ZoomEnabled && enabled.DesktopGrid ? workspace?.Center ?? ZoomWorkspace.Home : null;
    internal void ResetWorkspace()
    {
        workspaceView?.Close();
        workspace?.Reset();
        workspace = null;
        desktopIcon?.RefreshGrid();
    }
    AppWindow? workspaceReturn;
    internal void ToggleWorkspace(nint source, CornerAction? corner = null)
    {
        if (workspaceView != null)
        {
            if (workspaceReturn != null) Desktop.Activate(workspaceReturn, false);
            workspaceView.Close();
            return;
        }
        var foreground = Desktop.ActivationTarget(source);
        // A corner is a trigger, not the intended focus of the zoom.
        ShowWorkspace(corner == null ? Desktop.Pointer() : null,
            corner == CornerAction.FitWorkspace ? 0 : -120, aboveFullscreen: true);
        if (workspaceView != null) workspaceReturn = foreground;
    }

    internal void ShowWorkspace(Point? pointer = null, int delta = 0, bool aboveFullscreen = false)
    {
        if (!ZoomEnabled) return;
        if (workspaceView != null) { workspaceView.Activate(); return; }
        var display = Desktop.Displays().FirstOrDefault(d => d.Primary);
        if (display == null) return;
        if (workspace?.Display != display) ResetWorkspace();
        workspace ??= new(display);
        if (workspace.Screen.Width >= WorkspaceCamera.World.Width || workspace.Screen.Height >= WorkspaceCamera.World.Height)
        {
            MessageBox.Show("The primary work area must be smaller than 15,360 × 8,640.", "16K workspace");
            return;
        }
        var view = workspaceView = new WorkspaceView(workspace, workspace.Snapshot(Desktop.Enumerate()), pointer, delta, enabled.Motion, enabled.EdgePanPercent)
        {
            Topmost = aboveFullscreen,
            CornerSettings = string.IsNullOrEmpty(enabled.Monitor) || enabled.Monitor == display.Key ? enabled : null
        };
        view.Closed += (_, _) => { workspaceReturn = null; workspaceView = null; desktopIcon?.RefreshGrid(); };
        view.Show();
        view.Activate();
    }
}
