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
        Configure(options with { ZoomDesktop = true }, []);
        check(Wheel() && workspaceView?.IsVisible == true, "desktop wheel opens the workspace when enabled");
        Configure(options, []);
        check(workspaceView == null && workspace == null, "disabling cancels the preview and clears the session");
        board.Close();
    }
}

internal static class WorkspaceTest
{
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
                var settings = new SettingsWindow(new(), _ => { }, prefs.Save);
                settings.ZoomDesktop.IsChecked = true;
                settings.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(prefs.Load() is { DesktopOverlay: true, ZoomDesktop: true }, "saving the prototype enables the desktop");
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

                // Only move or minimize our own fixtures.
                var first = Fixture("Project notes", .08, Brushes.Teal);
                var second = Fixture("Reference", .57, Brushes.SlateBlue);
                AppWindow[] fixtures = [first, second];
                await Task.Delay(240);
                var original = Desktop.WindowBounds(first.Handle)!.Value;
                WorkspaceView Show()
                {
                    var tiles = model.Snapshot(fixtures);
                    var window = new WorkspaceView(model, tiles, null, -240, 0);
                    window.Show();
                    window.UpdateLayout();
                    return window;
                }
                var view = Show();
                await Task.Delay(120);
                Check(view.Surface.Cards.Count == 2 && view.Surface.Cards.All(c => c.Live), "live DWM thumbnails for both fixtures");
                var card = view.Surface.Cards.Single(c => c.Tile.App == first);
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
