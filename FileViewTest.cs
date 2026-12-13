using System.Windows;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ResDock;

internal static class FileViewTest
{
    [DllImport("user32")] static extern nint WindowFromPoint(long point);
    [DllImport("user32")] static extern nint GetAncestor(nint window, uint flag);
    [DllImport("user32")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32")] static extern nint GetWindow(nint hwnd, uint command);

    static bool BrowserAboveDesktop(FileView browser, nint overlay)
    {
        // Another application can cover the test window. Verify their relative
        // order as well as making sure no click lands on the tested overlay.
        var p = browser.PointToScreen(new Point(250, 200));
        long packed = ((long)(int)p.Y << 32) | (uint)(int)p.X;
        if (GetAncestor(WindowFromPoint(packed), 2) == overlay) return false;
        var browserHandle = new WindowInteropHelper(browser).Handle;
        for (var h = GetWindow(overlay, 3); h != 0; h = GetWindow(h, 3)) // GW_HWNDPREV
            if (h == browserHandle) return true;
        return false;
    }

    internal static int Restore()
    {
        var log = Path.Combine(Path.GetTempPath(), "ResDock-desktop-restore.txt");
        var before = Desktop.IconView();
        if (before.Handle == 0) return 23;
        bool visible = Shell.IsWindowVisible(before.Handle);
        try
        {
            using (var helper = new TaskbarGuard(true))
            {
                Thread.Sleep(350);
                if (Shell.IsWindowVisible(before.Handle)) throw new IOException("Icon view still visible");
            }
            Thread.Sleep(350);
            if (Desktop.IconView() != before || Shell.IsWindowVisible(before.Handle) != visible)
                throw new IOException("View did not return to its initial state.");
            File.WriteAllText(log, $"PASS same Explorer view restored, initial visibility {visible}");
            return 0;
        }
        catch (Exception e) { File.WriteAllText(log, e.Message); return 23; }
        finally
        {
            if (visible && Desktop.IconView() == before && !Shell.IsWindowVisible(before.Handle))
                Desktop.SetBarVisible(before.Handle, true);
        }
    }
    internal static int Run()
    {
        var root = Directory.CreateTempSubdirectory("ResDock-files-test-");
        var log = Path.Combine(Path.GetTempPath(), "ResDock-files-test.txt");
        File.WriteAllText(log, "");
        void Check(bool ok, string test)
        {
            File.AppendAllText(log, (ok ? "PASS " : "FAIL ") + test + "\n");
            if (!ok) throw new Exception(test);
        }
        var app = new Application();
        var prefs = new Preferences(Path.Combine(root.FullName, "settings.json"));
        var dock = new DockWindow(new Pins(Path.Combine(root.FullName, "pins.txt")), prefs);
        dock.ContentRendered += async (_, _) =>
        {
            try
            {
                long? released = null;
                Check(!FileDragGuard.Stale(ref released, true, 0) &&
                      !FileDragGuard.Stale(ref released, true, 60000) &&
                      !FileDragGuard.Stale(ref released, false, 60100) &&
                      !FileDragGuard.Stale(ref released, true, 60200) &&
                      !FileDragGuard.Stale(ref released, false, 60300) &&
                       FileDragGuard.Stale(ref released, false, 61800), "drag guard allows held drags and catches missed releases");
                Check(!prefs.Load().LanSharing && !prefs.Load().DesktopOverlay, "both off by default");
                var changed = new DockOptions(DesktopOverlay: true, LanSharing: true);
                prefs.Save(changed);
                Check(prefs.Load() == changed, "options persist");
                var dir = root.CreateSubdirectory("Sample");
                dir.CreateSubdirectory("Music");
                dir.CreateSubdirectory("Pictures");
                File.WriteAllText(Path.Combine(dir.FullName, "Notes.txt"), "sample");
                File.AppendAllText(log, $"Desktop view found: {Desktop.IconView().Handle != 0}\n");
                string layout = Path.Combine(root.FullName, "desktop.json");
                var panel = new ThisPcIcon(dock, layout);
                panel.Position(panel.OpenDrives, new Point(175, 160));
                panel.Pin(dir.FullName);
                panel.Close();
                panel = new ThisPcIcon(dock, layout);
                Check(System.Windows.Controls.Canvas.GetLeft(panel.OpenDrives) == 175 && panel.Board.Children.Count == 2,
                    "desktop placement and shortcut survive reload");
                panel.Show();
                panel.OpenDrives.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                var browser = app.Windows.OfType<FileView>().Single();
                for (int i = 0; i < 60 && browser.Items.ItemsSource == null; i++) await Task.Delay(50);
                Check(panel.IsVisible && browser.Location.Text.Trim() == "This PC" && browser.Items.Items.Count > 0,
                    "single desktop icon opens ResDock drive list");
                var handle = new WindowInteropHelper(panel).Handle;
                foreach (int amount in new[] { 0, 58, 95 })
                {
                    dock.Configure(new DockOptions(Theme: "Glass", GlassTransparency: amount));
                    await Task.Delay(100);
                    var frame = browser.FileFrame;
                    var render = new RenderTargetBitmap((int)frame.ActualWidth, (int)frame.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    render.Render(frame);
                    var rgba = new byte[4];
                    render.CopyPixels(new Int32Rect(render.PixelWidth - 60, render.PixelHeight - 70, 1, 1), rgba, 4, 0);
                    Check(browser.AllowsTransparency && browser.Opacity == 1 && frame.Background == dock.Surface.Background &&
                        rgba[3] > 0 && Math.Abs(rgba[3] - (100 - amount) * 2.55) < 15 && BrowserAboveDesktop(browser, handle),
                        $"Files tracks {amount}% Glass with clickable background (alpha {rgba[3]})");
                }
                var second = new FileView(dock);
                second.Show();
                Check(second.FileFrame.Background == browser.FileFrame.Background, "new Files window shares current Glass setting");
                second.Close();
                foreach (var theme in new[] { "Glass", "Blue" })
                {
                    dock.Configure(new DockOptions(Theme: theme, GlassTransparency: 42));
                    // Reproduce an attempted raise of the full-screen desktop surface.
                    SetWindowPos(handle, 0, 0, 0, 0, 0, 0x13);
                    await Task.Delay(100);
                    Check(BrowserAboveDesktop(browser, handle), theme + " keeps Files above the desktop after a raise");
                }
                Check(browser.FileFrame.Background is SolidColorBrush { Color.A: 255 }, "Blue restores opaque Files background");
                browser.Navigate(dir.FullName);
                for (int i = 0; i < 60 && browser.Items.Items.Count == 0; i++) await Task.Delay(50);
                Check(browser.Items.Items.Count == 3, browser.Status.Text);
                browser.Query.Text = "Music";
                Check(browser.Items.Items.Count == 1, "filter files by name");
                browser.Query.Clear();
                var row = (FileView.Row)browser.Items.Items[0];
                Check(browser.ContextFor(row).Items.Count >= 5, "folder context menu");
                Check(FileView.FolderTarget(FileView.CreateShortcut(row.File.FullPath, root.FullName)) == row.File.FullPath, "create and resolve Windows folder shortcut");
                browser.Items.SelectedIndex = -1;
                browser.UpdateLayout();
                var view = (FrameworkElement)browser.Content;
                var shot = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                shot.Render(view);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(shot));
                using (var output = File.Create(Path.Combine(Path.GetTempPath(), "ResDock-files-test.png"))) png.Save(output);
                panel.Close();
                using var service = new LanService(root.FullName);
                var nearby = new NearbyWindow(dock, service);
                nearby.Show();
                await Task.Delay(150);
                Check(nearby.IsVisible && !service.Paired.Any(), "nearby window and isolated trust store");
                nearby.Close();
                using var other = new LanService(root.CreateSubdirectory("second").FullName);
                service.Pair(other.Self with { Name = "CYLON" }, true);
                other.Pair(service.Self, true);
                var dest = root.CreateSubdirectory("Receive");
                dock.UseLocalTestService(service);
                var computers = new ThisPcIcon(dock, layout);
                computers.Show();
                var device = computers.Board.Children.OfType<System.Windows.Controls.Button>().Single(b => b.Tag is Peer);
                Check(device.Content as string == "CYLON" && device.ContentTemplate == computers.OpenDrives.ContentTemplate,
                    "paired computer uses This PC artwork and its own name");
                Check(System.Windows.Controls.Canvas.GetTop(device) > 10, "device placed clear of existing shortcut");
                computers.Position(device, new Point(330, 12));
                computers.Save();
                computers.UpdateDevices();
                device = computers.Board.Children.OfType<System.Windows.Controls.Button>().Single(b => b.Tag is Peer);
                Check(System.Windows.Controls.Canvas.GetLeft(device) == 330, "paired icon retains its position");
                device.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                var remote = app.Windows.OfType<FileView>().Single(v => v.Remote);
                for (int i = 0; i < 80 && remote.Items.ItemsSource == null; i++) await Task.Delay(50);
                Check(remote.Heading.Text == "CYLON" && remote.Items.Items.Count > 0, "paired desktop icon opens remote drives");
                remote.Navigate(dest.FullName, other.Self);
                for (int i = 0; i < 60 && remote.Items.ItemsSource == null; i++) await Task.Delay(50);
                Check(remote.Status.Text.Contains("Paired device"), "paired folder in second window");
                var sample = Path.Combine(dir.FullName, "Notes.txt");
                remote.AcceptFiles(new DataObject(DataFormats.FileDrop, new[] { sample }), null);
                var target = Path.Combine(dest.FullName, "Notes.txt");
                for (int i = 0; i < 100 && !File.Exists(target); i++) await Task.Delay(50);
                Check(File.ReadAllText(target) == "sample", "browser file drop through paired connection");
                for (int i = 0; i < 60 && remote.Items.Items.Count == 0; i++) await Task.Delay(50);
                Check(remote.Items.Items.Count == 1, "browser shows copied item");
                service.Pair(other.Self, false);
                computers.UpdateDevices();
                Check(computers.Board.Children.Count == 2, "unpair removes device icon");
                computers.Close();
                browser.Close();
                dock.Close();
            }
            catch (Exception e) { File.AppendAllText(log, e.ToString()); app.Shutdown(21); }
        };
        try { return app.Run(dock); }
        finally { root.Delete(true); }
    }
}


public partial class DockWindow
{
    internal void UseLocalTestService(LanService service)
    {
        if (windowsPins != null || service.Self.Address != "127.0.0.1") throw new InvalidOperationException();
        sharing = service;
    }
}
