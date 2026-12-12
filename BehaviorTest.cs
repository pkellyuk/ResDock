using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
namespace ResDock;

static class BehaviorTest
{
    static readonly string log = Path.Combine(Path.GetTempPath(), "ResDock-behavior.txt");
    static void Check(bool ok, string name)
    {
        File.AppendAllText(log, (ok ? "PASS " : "FAIL ") + name + "\n");
        if (!ok) throw new InvalidOperationException(name);
    }
    public static int Run()
    {
        File.WriteAllText(log, "");
        var root = Directory.CreateTempSubdirectory("ResDock-options-").FullName;
        var prefs = new Preferences(Path.Combine(root, "settings.json"));
        var app = new Application();
        var dock = new DockWindow(new Pins(Path.Combine(root, "pins.txt")), prefs);
        dock.ContentRendered += async (_, _) =>
        {
            try
            {
                await Task.Delay(600);
                var dpi = VisualTreeHelper.GetDpi(dock).DpiScaleY;
                Check(prefs.Load() == new DockOptions(), "safe defaults");
                var changed = new DockOptions(true, false, true, 0, 108, true);
                prefs.Save(changed);
                Check(prefs.Load() == changed, "all settings round trip");
                prefs.Save(new());
                Check(!Desktop.Obstructs(new WindowInteropHelper(dock).Handle, dock.Footprint), "self ignored");
                Check(!Desktop.Obstructs(Shell.FindWindow("Shell_TrayWnd"), new Rect(0, 0, 10000, 10000)), "taskbar ignored");
                File.AppendAllText(log, "Observed overlap " + Desktop.Overlap(dock.Footprint) + "\n");
                foreach (var opt in new[] { new DockOptions(), new(false, false, true, 0, 108), new(false, true, false, 24, 52) })
                {
                    dock.Configure(opt);
                    await Task.Delay(250);
                    var rect = dock.Footprint;
                    var target = (opt.ScreenEdge ? SystemParameters.PrimaryScreenHeight : SystemParameters.WorkArea.Bottom) - opt.Gap;
                    Check(Math.Abs(rect.Bottom / dpi - target) < 1.5 && Math.Abs(rect.Height / dpi - opt.Height) < 2 &&
                        dock.Topmost == opt.StayOnTop, $"bottom {rect.Bottom / dpi:F1} target {target:F1}, height {rect.Height / dpi:F1} target {opt.Height}, topmost {dock.Topmost}");
                }
                dock.ShowSettings();
                await Task.Delay(200);
                var panel = app.Windows.OfType<SettingsWindow>().Single();
                panel.SizeSlider.Value = 98;
                await Task.Delay(150);
                Check(Math.Abs(dock.Footprint.Height / dpi - 98) < 2, "live resize");
                panel.Close();
                await Task.Delay(200);
                Check(Math.Abs(dock.Footprint.Height / dpi - 52) < 2, "cancel restores");
                dock.ShowSettings();
                panel = app.Windows.OfType<SettingsWindow>().Single();
                panel.Dodge.IsChecked = true;
                panel.Stay.IsChecked = false;
                panel.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(prefs.Load() == new DockOptions(true, false, false, 24, 52), "settings dialog saves independently");
                dock.Configure(new(true, false));
                dock.ApplyDodge(0, true, false, false);
                Check(dock.Opacity == 1, "debounce");
                dock.ApplyDodge(250, true, false, false);
                Check(dock.Opacity == 0, "overlap hides");
                dock.ApplyDodge(350, true, true, false);
                dock.ApplyDodge(550, true, true, false);
                Check(dock.Opacity == 1 && dock.Topmost, "edge reveal");
                var menu = new ContextMenu();
                menu.Items.Add("Test");
                dock.ShowMenu(menu);
                dock.ApplyDodge(1200, true, false, false);
                Check(dock.Opacity == 1, "menu hold");
                menu.IsOpen = false;
                var drag = new DodgeState();
                drag.Update(0, true, false, false, false);
                drag.Update(500, true, false, false, true);
                drag.Update(700, true, false, false, false);
                Check(!drag.Hidden, "interaction grace period");
                drag.Update(1000, true, false, false, false);
                Check(drag.Hidden, "rehide when interaction ends");
                var state = new DodgeState();
                state.Update(0, true, false, false, false);
                state.Update(300, true, false, false, false);
                state.Update(500, false, false, false, false);
                Check(state.Hidden, "transient clear ignored");
                state.Update(700, false, false, false, false);
                Check(!state.Hidden && !state.Revealing, "clear restores");
                dock.Configure(new());
                app.Shutdown(0);
            }
            catch (Exception e) { File.AppendAllText(log, e.ToString()); app.Shutdown(10); }
        };
        try { return app.Run(dock); }
        finally { Directory.Delete(root, true); }
    }

    public static int GuardChild()
    {
        using var guard = new TaskbarGuard();
        Thread.Sleep(8000);
        return 0;
    }

    public static int Recovery()
    {
        var bars = Desktop.Taskbars();
        if (bars.Count == 0 || bars.Any(b => !Shell.IsWindowVisible(b.Handle)) || Shell.OverflowVisible) return 11;
        bool Visible() => bars.All(b => Shell.IsWindowVisible(b.Handle));
        bool Hidden() => bars.All(b => !Shell.IsWindowVisible(b.Handle));
        try
        {
            using (var guard = new TaskbarGuard())
            {
                Check(SpinWait.SpinUntil(Hidden, 2000), "suppress native bars");
                using (var nested = new TaskbarLease()) nested.Suppress();
                Check(Hidden(), "already hidden stays hidden");
                guard.ExposeTray().GetAwaiter().GetResult();
                Check(Visible(), "tray temporary reveal");
                bool opened = Shell.ToggleOverflow().WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                Check(opened, "overflow with temporary reveal");
                Thread.Sleep(350);
                if (Shell.OverflowVisible) Shell.ToggleOverflow().WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                Check(SpinWait.SpinUntil(Hidden, 6500), "resume suppression after tray");
            }
            Check(SpinWait.SpinUntil(Visible, 1500), "normal restore");
            using var child = Process.Start(Environment.ProcessPath!, "--guard-test-child")!;
            Check(SpinWait.SpinUntil(Hidden, 3000), "child suppression");
            child.Kill();
            child.WaitForExit();
            Check(SpinWait.SpinUntil(Visible, 3000), "owner crash restore");
            return 0;
        }
        catch (Exception e) { File.AppendAllText(log, e.ToString()); return 12; }
        finally
        {
            foreach (var bar in bars)
                if (Desktop.Taskbars().Contains(bar) && !Shell.IsWindowVisible(bar.Handle)) Desktop.SetBarVisible(bar.Handle, true);
        }
    }
}


