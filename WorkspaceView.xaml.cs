using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static ResDock.WindowThumbnails;

namespace ResDock;

internal partial class WorkspaceView : Window
{
    readonly ZoomWorkspace workspace;
    internal readonly WorkspaceCamera Camera;
    readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    readonly int motion, edgePanPercent;
    readonly List<AppWindow> restoring = [];
    long previous, edgeSince, lastRefresh;
    readonly List<AppWindow> awakened = [];
    double target = 1, startZoom, duration;
    long started;
    Point startCenter, endCenter;
    WorkspaceCard? activate;
    bool gliding, entering;
    Point anchor, press, last;
    Vector offset;
    WorkspaceCard? held;
    bool dragging;
    bool picking;
    internal DockOptions? CornerSettings { get; init; }

    internal WorkspaceView(ZoomWorkspace workspace, List<ZoomWorkspace.Tile> tiles, Point? pointer, int delta, int motion, int edgePanPercent = 130)
    {
        InitializeComponent();
        this.workspace = workspace;
        this.motion = motion;
        this.edgePanPercent = edgePanPercent;
        var area = workspace.Display.Bounds;
        Left = area.Left; Top = area.Top; Width = area.Width; Height = area.Height - 1;
        Camera = new(workspace.Screen, workspace.Center);
        Picker.Content = tiles.Count == 1 ? "1 window  ▾" : $"{tiles.Count} windows  ▾";
        Picker.IsEnabled = tiles.Count > 0;
        timer.Tick += Tick;
        Loaded += (_, _) =>
        {
            Camera.Canvas = Surface.RenderSize;
            var handle = new WindowInteropHelper(this).Handle;
            if (tiles.Count > 0) Desktop.KeepSourcesRendering(handle);
            Surface.Initialize(Camera, tiles, handle);
            anchor = pointer.HasValue ? Surface.PointFromScreen(pointer.Value) : Camera.Middle;
            target = delta < 0 ? Math.Clamp(Math.Pow(1.25, delta / 120d), Camera.Minimum, .95) : Camera.Minimum;
            if (motion == 0 || delta == 0) Camera.ZoomAt(target, anchor);
            else Glide(target, anchor);
            if (pointer.HasValue) Camera.AimAt(Camera.WorldAt(anchor));
            Render();
            previous = Environment.TickCount64;
            timer.Start();
        };
        ContentRendered += (_, _) =>
        {
            if (!IsVisible) return;
            // Only wake windows parked by this workspace, after the overview covers them.
            foreach (var card in Surface.Cards)
            {
                if (!card.Live || !workspace.WakeForPreview(card.Tile.App)) continue;
                awakened.Add(card.Tile.App);
                restoring.Add(card.Tile.App);
            }
        };
        Closed += (_, _) =>
        {
            StopGlide();
            timer.Stop();
            Surface.Release();
            foreach (var app in awakened) Desktop.Park(app);
        };
    }

    void Render()
    {
        Percent.Text = $"{Math.Round(Camera.Zoom * 100)}%";
        UpdatePosition();
        Surface.Update();
    }

    void UpdatePosition()
    {
        int count = Surface.Cards.Count(c => Camera.Frame.Contains(c.Tile.Center));
        PositionLabel.Text = $"{count} in view     ·     X  {Camera.WorkCenter.X:N0}     Y  {Camera.WorkCenter.Y:N0}";
    }

    internal void Follow(Point p)
    {
        var previousCenter = Camera.WorkCenter;
        Camera.AimAt(Camera.WorldAt(p));
        if (previousCenter == Camera.WorkCenter) return;
        UpdatePosition();
        Surface.InvalidateVisual();
    }

    void StopGlide()
    {
        CompositionTarget.Rendering -= OnFrame;
        gliding = entering = false;
        activate = null;
        target = Camera.Zoom;
    }

    void Glide(double zoom, Point pointer, Point? destination = null, WorkspaceCard? focus = null)
    {
        StopGlide();
        startZoom = Camera.Zoom;
        startCenter = Camera.Center;
        target = zoom;
        anchor = pointer;
        entering = zoom == 1;
        endCenter = destination ?? Camera.WorldAt(pointer);
        activate = focus;
        started = Environment.TickCount64;
        duration = motion == 0 ? 0 : Math.Clamp(motion * (entering ? 2.4 : 1.5), 140, 600);
        gliding = true;
        CompositionTarget.Rendering += OnFrame;
        if (duration == 0) OnFrame(null, EventArgs.Empty);
    }

    void OnFrame(object? sender, EventArgs e)
    {
        if (!gliding) return;
        double t = duration == 0 ? 1 : Math.Clamp((Environment.TickCount64 - started) / duration, 0, 1);
        double eased = t * t * (3 - 2 * t);
        double zoom = t == 1 ? target : startZoom * Math.Pow(target / startZoom, eased);
        Camera.ZoomAt(zoom, anchor);
        if (entering)
        {
            // Pan early, while the view is wide, and settle directly on the chosen area.
            double pan = startZoom == 1 ? eased : (1 - startZoom / zoom) / (1 - startZoom);
            Camera.CenterOn(startCenter + (endCenter - startCenter) * pan);
            Camera.AimAt(endCenter);
        }
        else if (Surface.IsMouseOver) Camera.AimAt(Camera.WorldAt(Mouse.GetPosition(Surface)));
        Render();
        if (t < 1) return;
        var focus = activate;
        bool commit = entering;
        StopGlide();
        if (commit) ApplyArea(focus);
    }

    void Tick(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        double elapsed = Math.Clamp(now - previous, 1, 50);
        previous = now;
        if (picking || !IsVisible) return;
        // SW_SHOWNOACTIVATE can raise a source even without activating it.
        for (int i = restoring.Count - 1; i >= 0; --i)
        {
            var app = restoring[i];
            if (Desktop.Minimized(app)) continue;
            Desktop.PlaceBehindPreview(app, new WindowInteropHelper(this).Handle);
            restoring.RemoveAt(i);
        }
        // DWM streams pixels itself. Recheck source geometry after restores and resizes.
        if (now - lastRefresh >= 50)
        {
            lastRefresh = now;
            bool changed = false;
            foreach (var card in Surface.Cards)
                if (card.OnScreen) changed |= card.RefreshSize();
            if (changed) Render();
        }
        if (gliding) { edgeSince = 0; return; }
        if (Camera.Zoom >= 1 || !IsActive) { edgeSince = 0; return; }
        var pointer = Desktop.Pointer();
        // Holding an activation corner must not start scrolling the workspace.
        if (!dragging && CornerSettings is { HasCorners: true } options &&
            CornerTracker.ActionAt(options, CornerTracker.Hit(workspace.Display.Screen, pointer)) != CornerAction.Off)
        {
            edgeSince = 0;
            return;
        }
        var p = Surface.PointFromScreen(pointer);
        if (!Surface.IsMouseCaptured && !Surface.IsMouseOver)
        {
            // Allow the physical top and bottom edges too, without panning over toolbar controls.
            var mouse = PointFromScreen(pointer);
            if (!workspace.Display.Contains(pointer) || mouse.Y > 8 && mouse.Y < ActualHeight - 8)
            { edgeSince = 0; return; }
        }
        if (WorkspaceCamera.Edge(p, Camera.Canvas, edgePanPercent).LengthSquared == 0) { edgeSince = 0; return; }
        // Give the pointer time to cross the edge band on its way to the toolbar.
        if (edgeSince == 0) edgeSince = now;
        if (!dragging && now - edgeSince < 220) return;
        ScrollEdge(p, elapsed);
    }
    internal void ScrollEdge(Point p, double elapsed)
    {
        var velocity = WorkspaceCamera.Edge(p, Camera.Canvas, edgePanPercent);
        if (velocity.LengthSquared == 0 || Surface.IsMouseCaptured && (!dragging || held == null)) return;
        var before = Camera.Center;
        Camera.Pan(velocity * (elapsed / 1000));
        if (Camera.Center == before) return;
        if (dragging) MoveHeld(p);
        Camera.AimAt(Camera.WorldAt(p));
        Render();
    }

    internal void Zoom(int delta, Point p)
    {
        if (Surface.IsMouseCaptured) return;
        anchor = p;
        Follow(p);
        target = Math.Clamp(target * Math.Pow(1.25, delta / 120d), Camera.Minimum, 1);
        if (target > .998 && delta > 0) target = 1;
        Glide(target, p);
    }
    void Wheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        Zoom(e.Delta, Surface.IsMouseOver ? e.GetPosition(Surface) : Camera.Project(Camera.WorkCenter));
    }
    void ZoomOut(object sender, RoutedEventArgs e) => Zoom(-120, Camera.Project(Camera.WorkCenter));
    void ZoomIn(object sender, RoutedEventArgs e) => Zoom(120, Camera.Project(Camera.WorkCenter));
    void Fit(object sender, RoutedEventArgs e) => Glide(Camera.Minimum, Camera.Middle);
    void Home(object sender, RoutedEventArgs e) => FocusArea(ZoomWorkspace.Home);
    void FocusArea(Point center)
    {
        StopGlide();
        Camera.ZoomAt(target = Math.Max(Camera.Minimum, .65), Camera.Middle);
        Camera.CenterOn(center);
        Camera.AimAt(center);
        Render();
    }
    void Pick(object sender, RoutedEventArgs e)
    {
        var menu = DockWindow.FileMenu(Picker);
        foreach (var card in Surface.Cards)
            DockWindow.Add(menu, card.Tile.App.Title, () =>
            {
                Surface.Select(card);
                FocusArea(card.Tile.Center);
            });
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        picking = true;
        menu.Closed += (_, _) => picking = false;
        menu.IsOpen = true;
    }

    void RightUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ZoomHere(e.GetPosition(Surface));
    }

    internal void ZoomHere(Point point)
    {
        if (Surface.IsMouseCaptured || picking || entering) return;
        Commit(point: Camera.WorldAt(point));
    }

    void Down(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        BeginDrag(e.GetPosition(Surface), e.ClickCount == 2);
    }
    internal void BeginDrag(Point point, bool twice = false)
    {
        press = last = point;
        var hit = Surface.Hit(press);
        if (twice) { Commit(hit, Camera.WorldAt(press)); return; }
        Camera.AimAt(Camera.WorldAt(point));
        if (!Surface.CaptureMouse()) return;
        StopGlide();
        held = hit;
        if (hit != null)
        {
            offset = Camera.WorldAt(press) - hit.Tile.Bounds.TopLeft;
            Surface.Select(hit);
        }
        Render();
    }
    void MoveHeld(Point p)
    {
        if (held == null) return;
        var rect = held.Tile.Bounds;
        held.Tile = held.Tile with { Bounds = WorkspaceCamera.Move(rect, Camera.WorldAt(p) - offset - rect.TopLeft) };
    }
    void Move(object sender, MouseEventArgs e)
    {
        if (!Surface.IsMouseCaptured)
        {
            if (!picking && !entering && IsLoaded) Follow(e.GetPosition(Surface));
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed) { Surface.ReleaseMouseCapture(); return; }
        DragTo(e.GetPosition(Surface));
    }
    internal void DragTo(Point p)
    {
        if (!dragging && (p - press).Length < SystemParameters.MinimumHorizontalDragDistance) return;
        dragging = true;
        if (held != null) MoveHeld(p);
        else Camera.Pan(last - p);
        Camera.AimAt(Camera.WorldAt(p));
        last = p;
        Render();
    }
    void Up(object sender, MouseButtonEventArgs e)
    {
        if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
    }
    void Lost(object sender, MouseEventArgs e) { dragging = false; held = null; }
    void Keys(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Enter: Commit(); break;
            case Key.Home: FocusArea(ZoomWorkspace.Home); break;
            case Key.F: Fit(sender, e); break;
            case Key.Add: case Key.OemPlus: ZoomIn(sender, e); break;
            case Key.Subtract: case Key.OemMinus: ZoomOut(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }
    void Cancel(object sender, RoutedEventArgs e) => Close();
    void WorkHere(object sender, RoutedEventArgs e) => Commit();
    internal void Commit(WorkspaceCard? focus = null, Point? point = null)
    {
        Glide(1, Camera.Middle, focus?.Tile.Center ?? point ?? Camera.WorkCenter, focus);
    }

    void ApplyArea(WorkspaceCard? focus)
    {
        timer.Stop();
        var tiles = Surface.Cards.Select(c => c.Tile).ToArray();
        workspace.Apply(Camera.Center, tiles);
        awakened.Clear();
        Close();
        if (focus != null) Desktop.Activate(focus.Tile.App, false);
    }
}

internal sealed class WorkspaceCard(ZoomWorkspace.Tile tile)
{
    internal ZoomWorkspace.Tile Tile = tile;
    nint thumbnail;
    Size source;
    internal bool OnScreen { get; private set; }
    internal bool Live => thumbnail != 0;
    internal void Register(nint target)
    {
        Release();
        if (!Desktop.StillOwned(Tile.App) || DwmRegisterThumbnail(target, Tile.App.Handle, out thumbnail) != 0) return;
        RefreshSize();
    }
    internal bool RefreshSize()
    {
        if (!Live) return false;
        if (DwmQueryThumbnailSourceSize(thumbnail, out long size) != 0 || (uint)size == 0 || (uint)(size >> 32) == 0)
        { Release(); return true; }
        var next = new Size((uint)size, (uint)(size >> 32));
        if (source == next) return false;
        source = next;
        return true;
    }
    internal void Release()
    {
        if (thumbnail != 0) DwmUnregisterThumbnail(thumbnail);
        thumbnail = 0;
        OnScreen = false;
    }
    internal void Draw(Rect box, Rect clip, Point origin, double dpi)
    {
        if (!Live) return;
        var props = new Properties { Flags = 8 };
        if (box.Width > 6 && box.Height > 30)
        {
            var dest = new Rect(box.X + 2, box.Y + 25, box.Width - 4, box.Height - 27);
            var cut = Rect.Intersect(dest, clip);
            if (cut.Width >= 2 && cut.Height >= 2)
            {
                // A previously hidden window may have resized while offscreen.
                if (!OnScreen) RefreshSize();
                if (!Live) return;
                int X(double x) => (int)Math.Round((x + origin.X) * dpi);
                int Y(double y) => (int)Math.Round((y + origin.Y) * dpi);
                int U(double x) => (int)Math.Round((x - dest.X) * source.Width / dest.Width);
                int V(double y) => (int)Math.Round((y - dest.Y) * source.Height / dest.Height);
                props = new Properties
                {
                    Flags = 1 | 2 | 4 | 8, Visible = 1, Opacity = 255,
                    Destination = new(X(cut.Left), Y(cut.Top), X(cut.Right), Y(cut.Bottom)),
                    Source = new(U(cut.Left), V(cut.Top), U(cut.Right), V(cut.Bottom))
                };
            }
        }
        bool showing = props.Visible != 0;
        if (!showing && !OnScreen) return;
        OnScreen = showing;
        if (Live && DwmUpdateThumbnailProperties(thumbnail, ref props) != 0) Release();
    }
}
