using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ResDock;

internal sealed partial class FileSession
{
    internal void CheckWorkspaceWheel(string folder, Action<bool, string> check)
    {
        testRoot = folder;
        var board = new ThisPcIcon(this);
        board.Show();
        bool Wheel()
        {
            var e = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            board.Board.RaiseEvent(e);
            return e.Handled;
        }
        var options = new DockOptions(DesktopOverlay: true);
        Configure(options, []);
        check(!Wheel() && workspaceView == null, "desktop wheel unchanged by default");
        Configure(options with { ZoomDesktop = true, DesktopGrid = true }, []);
        board.RefreshGrid();
        check(board.Board.Background is DrawingBrush, "grid is painted behind desktop icons");
        check(Wheel() && workspaceView?.IsVisible == true, "desktop wheel opens the workspace when enabled");
        ToggleWorkspace(Desktop.GetForegroundWindow());
        check(workspaceView == null, "gesture cancels wheel zoom");
        var full = new Window { Title = "Workspace fullscreen test", WindowStyle = WindowStyle.None,
            WindowState = WindowState.Maximized, Topmost = true, Opacity = .03 };
        full.Show();
        full.Activate();
        check(full.IsActive, $"fullscreen source active {full.WindowState} {Desktop.GetForegroundWindow()} {new WindowInteropHelper(full).Handle}");
        ToggleWorkspace(new WindowInteropHelper(full).Handle);
        check(workspaceView is { IsVisible: true, Topmost: true }, "gesture opens workspace over fullscreen");
        ToggleWorkspace(Desktop.GetForegroundWindow());
        check(workspaceView == null && workspaceReturn == null, "second gesture leaves workspace without committing");
        check(full.IsActive && full.WindowState == WindowState.Maximized, $"gesture returns focus to fullscreen source {full.WindowState} {full.IsActive} {Desktop.GetForegroundWindow()} {new WindowInteropHelper(full).Handle}");
        Configure(options with { ZoomDesktop = true, DesktopGrid = true, Motion = 0 }, []);
        foreach (var action in new[] { CornerAction.ZoomOut, CornerAction.FitWorkspace })
        {
            ToggleWorkspace(new WindowInteropHelper(full).Handle, action);
            var camera = workspaceView!.Camera;
            check(workspaceView.Topmost && camera.Zoom == (action == CornerAction.ZoomOut ? Math.Max(.8, camera.Minimum) : camera.Minimum),
                $"fullscreen corner action {action} opens at the expected scale");
            ToggleWorkspace(Desktop.GetForegroundWindow(), action);
            check(workspaceView == null && full.IsActive, "corner returns to fullscreen source");
        }
        full.Close();
        Wheel();
        Configure(options, []);
        check(workspaceView == null && workspace == null, "disabling cancels the preview and clears the session");
        board.RefreshGrid();
        check(board.Board.Background == Brushes.Transparent, "grid can be disabled");
        board.Close();
    }
}

internal static class WorkspaceTest
{
    [System.Runtime.InteropServices.DllImport("user32")]
    static extern nint GetWindow(nint hwnd, int command);

    [System.Runtime.InteropServices.DllImport("user32")]
    static extern nint WindowFromPoint(long point);
    [System.Runtime.InteropServices.DllImport("user32")]
    static extern nint GetDC(nint hwnd);
    [System.Runtime.InteropServices.DllImport("user32")]
    static extern int ReleaseDC(nint hwnd, nint dc);
    [System.Runtime.InteropServices.DllImport("gdi32")]
    static extern uint GetPixel(nint dc, int x, int y);

    // Sample only the centre of our own test tile. WPF RenderTargetBitmap
    // omits native thumbnails, so a handle check alone can miss frozen frames.
    static async Task<int> CountFrames(WorkspaceView view, WorkspaceCard card)
    {
        var source = (Window)HwndSource.FromHwnd(card.Tile.App.Handle)!.RootVisual;
        var original = source.Content;
        var bar = new System.Windows.Shapes.Rectangle { Fill = Brushes.Lime, Width = source.Width / 3 };
        source.Content = bar;
        Point p = default;
        await Task.Delay(220);
        var window = new WindowInteropHelper(view).Handle;
        bool VisibleProbe()
        {
            var box = view.Camera.Project(card.Tile.Bounds);
            foreach (var fraction in new[] { .5, .3, .7, .2, .8 })
            {
                p = view.Surface.PointToScreen(new Point(box.Left + box.Width / 2, box.Top + box.Height * fraction));
                if (WindowFromPoint(((long)p.Y << 32) | (uint)p.X) == window) return true;
            }
            return false;
        }
        int changes = 0;
        try
        {
            // Try another part of the overview if a topmost window covers the tile.
            foreach (double offset in new[] { .36, -.36 })
            {
                if (VisibleProbe()) break;
                view.Camera.CenterOn(card.Tile.Center - new Vector(offset * view.Camera.Canvas.Width / view.Camera.Scale, 0));
                view.Surface.Update();
                await Task.Delay(220);
            }
            for (int i = 0; i < 12; ++i)
            {
                bar.HorizontalAlignment = i % 2 == 0 ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                await Task.Delay(80);
                if (!VisibleProbe()) return -1;
                var dc = GetDC(0);
                uint color;
                try { color = GetPixel(dc, (int)p.X, (int)p.Y); }
                finally { ReleaseDC(0, dc); }
                bool green = (color & 255) < 50 && ((color >> 8) & 255) > 200 && (color >> 16) < 50;
                bool teal = (color & 255) < 50 && ((color >> 8) & 255) is > 90 and < 165 && (color >> 16) is > 90 and < 165;
                if (i % 2 == 0 ? green : teal) changes++;
            }
        }
        finally { source.Content = original; }
        return changes;
    }

    static bool Behind(nint source, Window overview)
    {
        var handle = new WindowInteropHelper(overview).Handle;
        for (int i = 0; i < 1024 && source != 0; i++)
        {
            source = GetWindow(source, 3); // GW_HWNDPREV
            if (source == handle) return true;
        }
        return false;
    }

    internal static int Run()
    {
        var log = Path.Combine(Path.GetTempPath(), "ResDock-workspace-test.txt");
        File.WriteAllText(log, "");
        void Check(bool success, string label)
        {
            File.AppendAllText(log, (success ? "PASS " : "FAIL ") + label + "\n");
            if (!success) throw new InvalidOperationException(label);
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        DockWindow.ApplyTheme(new());
        var display = Desktop.Displays().First(d => d.Primary);
        var area = display.Bounds;
        var model = new ZoomWorkspace(display);
        var folder = Directory.CreateTempSubdirectory("ResDock-workspace-test-");
        AppWindow Fixture(string title, double x, Brush brush)
        {
            var w = new Window { Title = title, Width = area.Width * .3, Height = area.Height * .34,
                Left = area.Left + area.Width * x, Top = area.Top + area.Height * .24,
                WindowStartupLocation = WindowStartupLocation.Manual, Background = brush,
                Content = new TextBlock { Text = title, FontSize = 23, Margin = new(24), Foreground = Brushes.White } };
            w.Show();
            return new(new WindowInteropHelper(w).Handle, (uint)Environment.ProcessId, Environment.ProcessPath!, title);
        }
        app.Startup += async (_, _) =>
        {
            try
            {
                var prefs = new Preferences(Path.Combine(folder.FullName, "settings.json"));
                Check(!prefs.Load().ZoomDesktop, "16K workspace is opt-in");
                var settings = new SettingsWindow(new(), _ => { }, prefs.Save, folder.FullName);
                settings.Show();
                settings.UpdateLayout();
                var sections = settings.Sections.Children.OfType<Expander>().ToArray();
                Check(sections.Length == 7 && sections.All(s => !s.IsExpanded), "settings opens with seven compact sections");
                void SnapshotSettings(string name)
                {
                    settings.UpdateLayout();
                    var panel = (FrameworkElement)settings.Content;
                    var bitmap = new RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(panel);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var output = File.Create(Path.Combine(Path.GetTempPath(), "ResDock-settings-" + name + ".png"));
                    png.Save(output);
                }
                Check(new[] { settings.TopLeftCorner, settings.TopRightCorner, settings.BottomLeftCorner, settings.BottomRightCorner }
                    .All(picker => picker.SelectedValue is CornerAction.Off), "corner selectors default to Off");
                settings.TopLeftCorner.SelectedValue = CornerAction.ZoomOut;
                settings.TopRightCorner.SelectedValue = CornerAction.TaskManager;
                settings.BottomLeftCorner.SelectedValue = CornerAction.Overview;
                settings.BottomRightCorner.SelectedValue = CornerAction.TaskView;
                SnapshotSettings("compact");
                settings.ToggleSections.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                settings.Width = settings.MinWidth;
                await Task.Delay(120);
                SnapshotSettings("narrow");
                settings.BottomLeftCorner.BringIntoView();
                await Task.Delay(100);
                SnapshotSettings("corners");
                Check(sections.All(s => s.IsExpanded) && settings.SettingsScroll.ScrollableHeight > 0 &&
                    settings.SaveButton.IsVisible, "expand all keeps the save button visible");
                settings.ToggleSections.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(sections.All(s => !s.IsExpanded), "collapse all closes every section");
                var header = (System.Windows.Controls.Primitives.ToggleButton)
                    settings.DesktopSection.Template.FindName("SectionButton", settings.DesktopSection);
                var toggle = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(header);
                ((System.Windows.Automation.Provider.IToggleProvider)toggle).Toggle();
                settings.UpdateLayout();
                Check(settings.DesktopSection.IsExpanded && settings.EdgePanSlider.IsVisible,
                    "section header opens the workspace controls");
                SnapshotSettings("desktop");
                Check(settings.EdgePanSlider.Value == 130, "edge pan defaults to 130 percent");
                settings.EdgePanSlider.Value = 180;
                settings.DesktopGrid.IsChecked = true;
                settings.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(prefs.Load() is { TopLeft: CornerAction.ZoomOut, TopRight: CornerAction.TaskManager,
                    BottomLeft: CornerAction.Overview, BottomRight: CornerAction.TaskView }, "corner assignments persist independently");
                Check(prefs.Load() is { DesktopOverlay: true, ZoomDesktop: true, DesktopGrid: true, EdgePanPercent: 180 }, "grid option persists and enables the workspace");
                var reopened = new SettingsWindow(prefs.Load(), _ => { }, _ => { }, folder.FullName);
                Check(reopened.DesktopSection.IsExpanded && !reopened.FilesSection.IsExpanded,
                    "settings remembers the open section independently of options");
                reopened.Close();
                var camera = new WorkspaceCamera(new(3840, 2160), ZoomWorkspace.Home) { Canvas = new Size(1920, 1080) };
                var cursor = new Point(1300, 380);
                var anchor = camera.WorldAt(cursor);
                camera.ZoomAt(.6, cursor);
                Check((camera.WorldAt(cursor) - anchor).Length < .001, "wheel zoom preserves the point under the cursor");
                camera.ZoomAt(.01, cursor);
                Check(camera.Zoom == .25 && camera.Center == ZoomWorkspace.Home, "4K fits the entire 16K world at 25%");
                camera.ZoomAt(.75, camera.Middle);
                camera.Pan(new(90000, -90000));
                Check(camera.Center == new Point(12800, 1440), "camera stays inside the virtual desktop");
                camera.AimAt(new(16000, -50));
                Check(camera.Frame.Right == 15360 && camera.Frame.Top == 0, "work area stops at the world edges");
                Check(WorkspaceCamera.Edge(new(0, 1079), camera.Canvas) is { X: < 0, Y: > 0 } &&
                    WorkspaceCamera.Edge(camera.Middle, camera.Canvas).Length == 0, "edge scrolling works on both axes and stops in the interior");

                Check(WorkspaceCamera.Edge(new(0, 540), camera.Canvas).X == -1365 &&
                    WorkspaceCamera.Edge(new(0, 540), camera.Canvas, 100).X == -1050 &&
                    WorkspaceCamera.Edge(new(0, 540), camera.Canvas, 0).Length == 0, "edge pan scales and switches off");

                // Only move or minimize our own fixtures.
                var first = Fixture("Project notes", .08, Brushes.Teal);
                var second = Fixture("Reference", .57, Brushes.SlateBlue);
                AppWindow[] fixtures = [first, second];
                await Task.Delay(240);
                var original = Desktop.WindowBounds(first.Handle)!.Value;
                // A real pointer resting near the edge would pan the tile away
                // from the fixed pixel probe. Enable panning only for its own test.
                WorkspaceView Show(int motion = 0, int edgePanPercent = 0)
                {
                    var tiles = model.Snapshot(fixtures);
                    var window = new WorkspaceView(model, tiles, null, -240, motion, edgePanPercent);
                    window.Show();
                    window.UpdateLayout();
                    return window;
                }
                var view = Show();
                await Task.Delay(120);
                Check(view.Surface.Cards.Count == 2 && view.Surface.Cards.All(c => c.Live), "live DWM thumbnails for both fixtures");
                var card = view.Surface.Cards.Single(c => c.Tile.App == first);
                view.Topmost = true;
                view.Camera.CenterOn(card.Tile.Center);
                view.Surface.Update();
                int frames = await CountFrames(view, card);
                view.Topmost = false;
                if (frames < 0) File.AppendAllText(log, "SKIP preview pixel test obscured by another window\n");
                else Check(frames >= 9, $"moving source matches {frames}/12 sampled preview frames");
                view.Close();
                view = Show(edgePanPercent: 130);
                card = view.Surface.Cards.Single(c => c.Tile.App == first);
                var p = view.Camera.Project(card.Tile.Center);
                view.BeginDrag(p);
                view.DragTo(p + new Vector(40, 30));
                var beforeEdge = view.Camera.Center;
                view.ScrollEdge(new(view.Camera.Canvas.Width - 1, view.Camera.Middle.Y), 45);
                Check(view.Camera.Center.X > beforeEdge.X && card.Tile.Center.X > view.Camera.Center.X, "edge pan carries the dragged window");
                Check((view.Camera.Project(view.Camera.WorkCenter) - new Point(view.Camera.Canvas.Width - 1, view.Camera.Middle.Y)).Length < .01,
                    "work area follows the pointer during edge scrolling");
                view.Surface.ReleaseMouseCapture();
                view.Close();
                Check(Desktop.WindowBounds(first.Handle) == original && model.ParkedCount == 0, "cancelling leaves native positions unchanged");

                view = Show();
                await Task.Delay(90);
                card = view.Surface.Cards.Single(c => c.Tile.App == first);
                p = view.Camera.Project(card.Tile.Center);
                var step = new Vector(64, 52);
                view.BeginDrag(p);
                view.DragTo(p + step * view.Camera.Scale);
                view.Surface.ReleaseMouseCapture();
                var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using (var output = File.Create(Path.Combine(Path.GetTempPath(), "ResDock-workspace-test.png"))) encoder.Save(output);
                view.Zoom(240, view.Camera.Middle);
                await Task.Delay(320);
                var moved = Desktop.WindowBounds(first.Handle)!.Value;
                Check(!view.IsVisible && Math.Abs(moved.Left - original.Left - step.X) <= 2 &&
                    Math.Abs(moved.Top - original.Top - step.Y) <= 2, $"zoom to 100% moves the real window by the requested pixels ({moved.Left-original.Left}, {moved.Top-original.Top}), center {model.Center}");
                var scene = model.Snapshot(fixtures);
                var index = scene.FindIndex(t => t.App == first);
                var far = new Point(13440, 7560);
                var tile = scene[index];
                scene[index] = tile with { Bounds = WorkspaceCamera.Move(tile.Bounds, far - tile.Center) };
                model.Apply(ZoomWorkspace.Home, scene);
                await Task.Delay(320);
                Check(model.ParkedCount == 1 && Desktop.Minimized(first) && !Desktop.Minimized(second), "only the distant window is minimized");
                view = Show();
                await Task.Delay(120);
                card = view.Surface.Cards.Single(c => c.Tile.App == first);
                Check((card.Tile.Center - far).Length < 1, "virtual placement survives reopening");
                Check(Behind(first.Handle, view), "resumed window stays behind the overview");
                Check(!Desktop.Minimized(first) && card.Live, "parked preview resumes with a live source");
                view.Camera.CenterOn(card.Tile.Center);
                view.Surface.Update();
                view.Topmost = true;
                frames = await CountFrames(view, card);
                view.Topmost = false;
                if (frames < 0) File.AppendAllText(log, "SKIP resumed pixel test obscured by another window\n");
                else Check(frames >= 9, $"resumed source matches {frames}/12 sampled preview frames");
                view.Close();
                await Task.Delay(240);
                Check(Desktop.Minimized(first), "cancel re-parks the preview source");
                view = Show();
                await Task.Delay(180);
                card = view.Surface.Cards.Single(c => c.Tile.App == first);
                view.Commit(card);
                await Task.Delay(350);
                Check(!Desktop.Minimized(first) && Desktop.Minimized(second), "entering another area switches native windows");
                model.Reset();
                await Task.Delay(320);
                Check(!Desktop.Minimized(second) && model.ParkedCount == 0, "reset restores parked windows");
                view = Show();
                var viewport = view.Camera.Center;
                var destination = viewport + new Vector(100, 60);
                view.Follow(view.Camera.Project(destination));
                Check(view.Camera.Center == viewport && (view.Camera.WorkCenter - destination).Length < .01,
                    "hover moves the work area without moving the overview");
                view.Commit();
                Check((model.Center - destination).Length < .01, "Work here opens the highlighted area");
                model.Reset();
                view = Show(130);
                await Task.Delay(350);
                var start = view.Camera.Zoom;
                destination = view.Camera.Center + new Vector(80, -40);
                view.ZoomHere(view.Camera.Project(destination));
                await Task.Delay(145);
                Check(view.IsVisible && view.Camera.Zoom > start && view.Camera.Zoom < 1, "right click glides through intermediate scales");
                await Task.Delay(400);
                Check(!view.IsVisible && (model.Center - destination).Length < .01, "right click lands at the pointer");
                model.Reset();
                using var session = new FileSession("test", null);
                session.CheckWorkspaceWheel(folder.FullName, Check);
                app.Shutdown();
            }
            catch (Exception ex) { File.AppendAllText(log, ex.ToString()); app.Shutdown(31); }
        };
        try { return app.Run(); }
        finally { folder.Delete(true); }
    }
}
