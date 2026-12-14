using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ResDock;

public partial class DockWindow
{
    // Exercise the dock's own shutdown path with temporary, loopback-only workers.
    internal Components AttachTestWorkers(string root) => components = new Components(this, 0, root);
}

internal static class ExitTest
{
    static readonly string log = Path.Combine(Path.GetTempPath(), "ResDock-exit-test.txt");

    internal static int Run()
    {
        var root = Directory.CreateTempSubdirectory("ResDock-exit-");
        File.WriteAllText(log, "");
        try
        {
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
                { ArgumentList = { "--exit-test-child", root.FullName } })!;
            if (!child.WaitForExit(25000))
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit();
                throw new TimeoutException("Test dock did not exit.");
            }
            if (child.ExitCode != 0) throw new IOException($"Test dock exited with code {child.ExitCode}.");
            File.AppendAllText(log, "PASS Exit ResDock terminated the dock process\n");
            return 0;
        }
        catch (Exception ex) { File.AppendAllText(log, ex.ToString()); return 29; }
        finally { root.Delete(true); }
    }

    internal static int Child(string root)
    {
        var app = new Application();
        var dock = new DockWindow(new Pins(Path.Combine(root, "pins.txt")), new Preferences(Path.Combine(root, "settings.json")));
        var workers = dock.AttachTestWorkers(root);
        Process[] processes = [];
        bool clicked = false, dockClosed = false, auxiliaryClosed = false;
        dock.Closed += (_, _) => dockClosed = true;
        dock.ContentRendered += async (_, _) =>
        {
            try
            {
                var files = new TaskCompletionSource<int>();
                var transfer = new TaskCompletionSource<int>();
                workers.Ready += (role, pid) => (role == "files" ? files : transfer).TrySetResult(pid);
                workers.Apply(new DockOptions(LanSharing: true, SearchShortcut: "Off"), false);
                workers.Browse(root);
                var ids = await Task.WhenAll(files.Task, transfer.Task).WaitAsync(TimeSpan.FromSeconds(12));
                processes = ids.Select(Process.GetProcessById).ToArray();
                foreach (var process in processes) _ = process.Handle; // Retain handles across exit.

                // An unowned hidden window would keep the default WPF application alive.
                var auxiliary = new Window { ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
                auxiliary.Closed += (_, _) => auxiliaryClosed = true;
                auxiliary.Show();
                auxiliary.Hide();
                var opened = new TaskCompletionSource<ContextMenu>(TaskCreationOptions.RunContinuationsAsynchronously);
                EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
                    new RoutedEventHandler((sender, _) => opened.TrySetResult((ContextMenu)sender)));
                var button = ((Panel)dock.Tray.Parent).Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "ResDock menu");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = await opened.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var exit = menu.Items.OfType<MenuItem>().Single(i => AutomationProperties.GetName(i) == "Exit ResDock");
                clicked = true;
                exit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            catch (Exception ex) { File.AppendAllText(log, ex.ToString()); app.Shutdown(29); }
        };
        int code = app.Run(dock);
        dock.WaitForShutdown();
        bool stopped = processes.Length == 2 && processes.All(p => p.HasExited && p.ExitCode == 0);
        foreach (var process in processes) process.Dispose();
        if (code != 0 || !clicked || !dockClosed || !auxiliaryClosed || !stopped)
        {
            File.AppendAllText(log, $"FAIL exit {code}, clicked {clicked}, dock closed {dockClosed}, auxiliary closed {auxiliaryClosed}, workers stopped {stopped}\n");
            return 29;
        }
        File.AppendAllText(log, "PASS dock, hidden window, Files and transfer worker closed cleanly\n");
        return 0;
    }
}
