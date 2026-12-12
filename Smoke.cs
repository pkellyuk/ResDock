using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ResDock;

static class Smoke
{
    public static void Attach(Application app, DockWindow dock)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ResDock-smoke");
        Directory.CreateDirectory(folder);
        var log = Path.Combine(folder, "results.txt");
        File.WriteAllText(log, "Started\n");
        var timeout = DateTime.UtcNow.AddSeconds(15);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            if (dock.Samples < 3 && DateTime.UtcNow < timeout) return;
            timer.Stop();
            int errors = 0;
            void Check(bool pass, string text)
            {
                if (!pass) errors++;
                File.AppendAllText(log, (pass ? "PASS " : "FAIL ") + text + "\n");
            }
            var s = dock.Latest;
            Check(Sampler.Percent(2, 1, 4) == 50 && Sampler.Percent(10, 1, 2) == 100, "CPU normalization");
            Check(dock.Samples >= 3, $"{dock.Samples} completed refreshes");
            Check(s?.Ram > 0, $"{s?.Ram} bytes of physical RAM");
            Check(s?.Stats.Values.Any(u => u.Cpu >= 0 && u.Bytes > 0) == true, "live CPU and working set");
            Check(dock.Apps.Children.Count > 0, $"{dock.Apps.Children.Count} tiles, {s?.Windows.Count} windows");
            Check(dock.Apps.Children.Cast<Tile>().All(t => t.Windows.All(w =>
                w.Path.Equals(t.ItemPath, StringComparison.OrdinalIgnoreCase))), "group membership");
            Check(Shell.IsWindowVisible(Shell.FindWindow("Shell_TrayWnd")), "native taskbar visible");
            Check(dock.Top + dock.ActualHeight - 16 <= SystemParameters.WorkArea.Bottom &&
                  dock.Left >= 0 && dock.Left + dock.ActualWidth <= SystemParameters.WorkArea.Right, "dock fits work area");
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(dock.ActualWidth * 2), (int)Math.Ceiling(dock.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            bmp.Render(dock);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var stream = File.Create(Path.Combine(folder, "dock.png"))) png.Save(stream);
            app.Shutdown(errors == 0 ? 0 : 7);
        };
        timer.Start();
    }
}

