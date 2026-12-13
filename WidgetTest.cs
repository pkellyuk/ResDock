using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace ResDock;

internal static class WidgetTest
{
    internal static int Run()
    {
        string log = Path.Combine(Path.GetTempPath(), "ResDock-widget-test.txt");
        File.WriteAllText(log, "");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        DockWindow.ApplyTheme(new());
        using var process = Process.GetCurrentProcess();
        var window = new Window { Width = 370, Height = 670, Title = "ResDock · Widget checks", ShowInTaskbar = false, ShowActivated = false };
        var board = new WidgetBoard(() => "Test PC", () => { }, window.Close);
        window.Content = board;
        async Task Measure(bool visible)
        {
            board.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            await Task.Delay(1200);
            var start = process.TotalProcessorTime;
            int before = board.Samples;
            var clock = Stopwatch.StartNew();
            await Task.Delay(9600);
            double core = (process.TotalProcessorTime - start).TotalMilliseconds * 100 / clock.ElapsedMilliseconds;
            int count = board.Samples - before;
            process.Refresh();
            File.AppendAllText(log, $"{(visible ? "Visible" : "Hidden")} · {count} polls · {core:F2}% of one core · {process.HandleCount} handles · {process.WorkingSet64 / 1048576} MiB\n");
            if (visible ? count is < 2 or > 4 : count != 0) throw new Exception("Widget refresh rate outside bounds");
        }
        window.ContentRendered += async (_, _) =>
        {
            try
            {
                if (!board.Transfers.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)) &&
                    !board.CalendarButton.Focusable) throw new Exception("Calendar is unreachable");
                await Measure(true);
                File.AppendAllText(log, board.Disk.Text + "\n");
                if (board.Ram.Value <= 0 || !board.Network.Text.Contains("/s")) throw new Exception("Missing resource sample");
                await Measure(false);
                await Measure(true);
                File.AppendAllText(log, "PASS hidden polling stops and visible polling resumes\n");
                app.Shutdown();
            }
            catch (Exception ex) { File.AppendAllText(log, ex.ToString()); app.Shutdown(27); }
        };
        return app.Run(window);
    }
}
