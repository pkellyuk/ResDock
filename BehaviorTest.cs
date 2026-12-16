using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ResDock;

static class BehaviorTest
{
    static readonly string log = Path.Combine(Path.GetTempPath(), "ResDock-behavior.txt");
    static void Check(bool ok, string name)
    {
        File.AppendAllText(log, (ok ? "PASS " : "FAIL ") + name + "\n");
        if (!ok) throw new InvalidOperationException(name);
    }
    static async Task CheckClose(DockWindow dock)
    {
        // Use only this test process's own disposable windows.
        Window Make(string title) => new()
        {
            Title = title,
            Width = 240,
            Height = 100,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        var first = Make("ResDock sample A");
        var second = Make("ResDock sample B");
        first.Show();
        second.Show();
        AppWindow Target(Window w) => new(new WindowInteropHelper(w).Handle,
            (uint)Environment.ProcessId, Environment.ProcessPath!, w.Title);
        var a = Target(first);
        var b = Target(second);
        var tile = new Tile(Environment.ProcessPath!) { Windows = [a, b] };
        int requests = 0;
        first.Closing += (_, e) => e.Cancel = ++requests == 1;
        async Task Click(string label)
        {
            var menu = dock.AppMenu(tile);
            var action = menu.Items.OfType<MenuItem>().Single(i =>
                System.Windows.Automation.AutomationProperties.GetName(i) == label);
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Task.Delay(200);
        }
        Check(!Desktop.RequestClose(a with { Pid = 0 }), "reject stale owner");
        await Click("Close — " + first.Title);
        Check(requests == 1 && first.IsVisible && second.IsVisible, "cancel close keeps both windows");
        await Click("Close — " + first.Title);
        Check(requests == 2 && !first.IsVisible && second.IsVisible, "close only selected window");
        tile.Windows = [b];
        await Click("Close window");
        Check(!second.IsVisible && !Desktop.RequestClose(b), "single close and stale handle");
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
                File.WriteAllText(Path.Combine(root, "settings.json"), "{\"Height\":59,\"Gap\":5,\"Dodge\":true}");
                Check(prefs.Load() == new DockOptions(true, true, false, 5, 59), "old settings default to 20 DIP reduction");
                var changed = new DockOptions(true, false, true, 0, 108, true, 0);
                Maintenance.Backup(root);
                prefs.Save(changed);
                Check(File.ReadAllText(Path.Combine(root, "backups", "before-v1", "settings.json")) == File.ReadAllText(Path.Combine(root, "settings.json.previous")), "settings migration preserves original");
                Maintenance.Export(Path.Combine(root, "diagnostics.zip"), root);
                using (var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(root, "diagnostics.zip")))
                    Check(zip.Entries.All(entry => entry.Name == "environment.json" || entry.Name.EndsWith("-health.log")), "diagnostics exclude preferences and identities");
                Check(!new DockOptions().HasCorners && new DockOptions { HotCorner = true }.Validated() is
                    { TopLeft: CornerAction.Overview, HotCorner: false }, "corners default off and preserve legacy opt-in");
                var corners = new CornerTracker();
                var screen = new Desktop.PixelRect(-1920, -100, 0, 980);
                var bindings = new DockOptions { TopLeft = CornerAction.ZoomOut, TopRight = CornerAction.FitWorkspace,
                    BottomLeft = CornerAction.TaskManager, BottomRight = CornerAction.Overview };
                CornerAction Hit(double x, double y, long now) => corners.Update(bindings, screen, new(x, y), now);
                Check(Hit(-1920,-100,0) == 0 && Hit(-1920,-100,549) == 0 && Hit(-1920,-100,550) == CornerAction.ZoomOut
                    && Hit(-1920,-100,3000) == 0, "corner waits and fires only once per visit");
                Check(Hit(-1,-100,3001) == 0 && Hit(-1,-100,3600) == CornerAction.FitWorkspace &&
                    Hit(-1920,979,3700) == 0 && Hit(-1920,979,4300) == CornerAction.TaskManager &&
                    Hit(-1,979,4400) == 0 && Hit(-1,979,5000) == CornerAction.Overview, "four independent corners on offset display");
                Check(Hit(0,979,5100) == 0 && Hit(-1,979,6000) == 0 && Hit(-1,979,6600) == CornerAction.Overview,
                    "leaving and returning rearms the corner");
                var clicks = new MiddleClicks(500, 4, 4);
                Check(!clicks.Down(10, 10, 1) && !clicks.Up(), "single middle click passes through");
                Check(clicks.Down(11, 9, 200) && clicks.Up(), "second middle click consumed as a pair");
                Check(!clicks.Down(10, 10, 240) && !clicks.Up() && !clicks.Down(10, 10, 800) && !clicks.Up()
                    && !clicks.Down(20, 10, 900) && !clicks.Up(), "triple, slow and distant clicks pass through");
                clicks.Reset();
                Check(!clicks.Down(20, 10, 950) && !clicks.Up(), "intervening input cancels double click");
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
                foreach (var opt in new[] { new DockOptions(Height: 59, Gap: 5), new DockOptions(StartReduction: 0),
                    new DockOptions(ScreenEdge: true, Height: 108, Gap: 0, StartReduction: 27), new DockOptions(Height: 52, StartReduction: 68) })
                {
                    dock.Configure(opt);
                    await Task.Delay(120);
                    var normal = dock.Footprint;
                    var center = normal.Left + normal.Width / 2;
                    dock.SetPanelBottom(SystemParameters.PrimaryScreenHeight);
                    dock.UpdateLayout();
                    var compact = dock.Footprint;
                    Check(Math.Abs(compact.Left + compact.Width / 2 - center) < 1.5 &&
                        Math.Abs(compact.Height / dpi - opt.StartHeight) < 1.5 &&
                        Math.Abs(compact.Bottom - normal.Bottom - opt.Gap * dpi) < 2,
                        $"centered Start reduction {opt.StartReduction}, height {compact.Height / dpi:F1}");
                    dock.SetPanelBottom(null);
                    dock.UpdateLayout();
                    Check(Math.Abs(dock.Footprint.Top - normal.Top) < 2 && Math.Abs(dock.Footprint.Width - normal.Width) < 2,
                        "Start dismissal restores geometry");
                }
                dock.Configure(new(false, true, false, 24, 52));
                await Task.Delay(160);
                dock.ShowSettings();
                await Task.Delay(200);
                var panel = app.Windows.OfType<SettingsWindow>().Single();
                panel.SizeSlider.Value = 76;
                foreach (var name in DockTheme.Themes.Keys)
                {
                    panel.ThemePicker.SelectedItem = name;
                    await Task.Delay(120);
                    var palette = DockTheme.Themes[name];
                    Check(dock.Surface.Background == app.FindResource("DockSurface") &&
                        dock.Date.Foreground.ToString() == ((Color)ColorConverter.ConvertFromString(palette.Muted)).ToString() &&
                        dock.Tray.Foreground.ToString() == ((Color)ColorConverter.ConvertFromString(palette.Text)).ToString(),
                        name + " live surface and controls");
                    prefs.Save(changed with { Theme = name });
                    Check(prefs.Load().Theme == name, name + " persists");
                    var bmp = new RenderTargetBitmap((int)Math.Ceiling(dock.ActualWidth), (int)Math.Ceiling(dock.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(dock);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bmp));
                    using var file = File.Create(Path.Combine(Path.GetTempPath(), "ResDock-" + name + ".png"));
                    png.Save(file);
                }
                Check(!panel.FollowAccent.IsEnabled, "Glass ignores Windows accent");
                panel.GlassSlider.Value = 80;
                Check(panel.GlassOptions.Visibility == Visibility.Visible &&
                    ((LinearGradientBrush)app.Resources["DockSurface"]).GradientStops.All(s => s.Color.A < 65),
                    "live Glass transparency");
                panel.GlassSlider.Value = 22;
                panel.ThemePicker.SelectedItem = "Blue";
                Check(panel.FollowAccent.IsEnabled && panel.FollowAccent.IsChecked == false, "original Blue by default");
                panel.FollowAccent.IsChecked = true;
                panel.FollowAccent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var tinted = DockTheme.Themes["Blue"].Tinted(DockTheme.WindowsAccent());
                Check(Equals(app.Resources["CurrentDockTheme"], tinted) && tinted != DockTheme.Themes["Blue"], "Windows accent applied live");
                prefs.Save(new DockOptions(FollowAccent: true));
                Check(prefs.Load().FollowAccent, "accent preference round trip");
                prefs.Save(new());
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
                Check(panel.ThemePicker.SelectedItem as string == "Blue", "theme cancel restores Blue");
                panel.ThemePicker.SelectedItem = "Light";
                Check(panel.HoverGroups.IsChecked == true, "hover groups defaults on");
                Check(panel.MiddleOverview.IsChecked == true, "middle overview defaults on");
                panel.MiddleOverview.IsChecked = false;
                panel.HoverGroups.IsChecked = false;
                panel.SyncPins.IsChecked = false;
                panel.Reduction.Value = 7;
                panel.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(prefs.Load() == new DockOptions(true, false, false, 24, 52, false, 7, "Light", SyncWindowsPins: false, HoverGroups: false) { MiddleOverview = false }, "settings dialog saves reduction, hover and middle overview preferences");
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
                Check(dock.Icon != null && panel.Icon != null, "dock and settings window icons");
                await CheckClose(dock);
                var full = new Window { Title = "ResDock fullscreen test", WindowStyle = WindowStyle.None,
                    WindowState = WindowState.Maximized, Topmost = true, Opacity = .03 };
                full.Show();
                full.Activate();
                await Task.Delay(120);
                Check(full.IsActive, $"fullscreen test window focused {full.WindowState} {Desktop.GetForegroundWindow()} {new WindowInteropHelper(full).Handle}");
                dock.ToggleLocalOverview(new WindowInteropHelper(full).Handle);
                await Task.Delay(150);
                Check(app.Windows.OfType<WindowOverview>().Single().IsActive, "local overview above fullscreen");
                dock.ToggleLocalOverview(Desktop.GetForegroundWindow());
                await Task.Delay(120);
                Check(full.IsActive && full.WindowState == WindowState.Maximized &&
                    !app.Windows.OfType<WindowOverview>().Any(), $"return to fullscreen without resizing {full.WindowState} {full.IsActive} {Desktop.GetForegroundWindow()} {new WindowInteropHelper(full).Handle}");
                full.Close();
                app.Shutdown(0);
            }
            catch (Exception e) { File.AppendAllText(log, e.ToString()); app.Shutdown(10); }
        };
        try { return app.Run(dock); }
        finally { Directory.Delete(root, true); }
    }

    public static int WorkArea()
    {
        var bar = Shell.FindWindow("Shell_TrayWnd");
        var monitor = Desktop.MonitorOf(bar);
        if (!Shell.IsWindowVisible(bar) || Desktop.Area(monitor) is not { } before ||
            Desktop.WindowBounds(bar) is not { } rect || !WorkAreaLease.Matches(before.Screen, before.Work, rect)) return 15;

        var app = new Application();
        var sample = new Window
        {
            Title = "ResDock maximization test",
            Width = 300,
            Height = 200,
            Left = 0,
            Top = 0,
            ShowActivated = false,
            Opacity = 0.03
        };
        sample.Loaded += async (_, _) =>
        {
            int result = 0;
            try
            {
                var handle = new WindowInteropHelper(sample).Handle;
                var expanded = before.Work with { Bottom = before.Screen.Bottom };
                async Task Measure(Desktop.PixelRect expected, string state)
                {
                    await Task.Delay(550);
                    var actual = Desktop.WindowBounds(handle, true);
                    var area = Desktop.Area(monitor)?.Work;
                    Check(area == expected, $"{state} work area {area}");
                    Check(actual.HasValue && Math.Abs(actual.Value.Bottom - expected.Bottom) <= 1,
                        $"{state} maximized frame {actual}");
                }
                Check(!WorkAreaLease.Matches(before.Screen, before.Work with { Bottom = before.Work.Bottom - 10 }, rect),
                    "skip shared bottom reservation");
                sample.WindowState = WindowState.Maximized;
                await Measure(before.Work, "initial");
                using (var guard = new TaskbarGuard())
                {
                    await Measure(expanded, "existing");
                    sample.WindowState = WindowState.Normal;
                    await Task.Delay(150);
                    sample.WindowState = WindowState.Maximized;
                    await Measure(expanded, "new");
                }
                await Measure(before.Work, "restored");
                using var child = Process.Start(Environment.ProcessPath!, "--guard-test-child")!;
                try
                {
                    for (int i = 0; i < 50 && Desktop.Area(monitor)?.Work != expanded; i++) await Task.Delay(80);
                    await Measure(expanded, "child");
                }
                finally
                {
                    if (!child.HasExited) child.Kill();
                    await child.WaitForExitAsync();
                }
                await Measure(before.Work, "crash recovery");
                Check(Shell.IsWindowVisible(bar), "native taskbar restored after crash");
            }
            catch (Exception e) { File.AppendAllText(log, e.ToString()); result = 16; }
            finally
            {
                if (Desktop.Area(monitor) is { } now && now.Screen == before.Screen && now.Work.Bottom == before.Screen.Bottom)
                    Desktop.SetArea(now.Work with { Bottom = before.Work.Bottom });
                if (Desktop.Taskbars().Any(t => t.Handle == bar) && !Shell.IsWindowVisible(bar)) Desktop.SetBarVisible(bar, true);
                app.Shutdown(result);
            }
        };
        return app.Run(sample);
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

                bool opened = Shell.ToggleOverflow().WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                Check(opened && Hidden(), "overflow without taskbar reveal");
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
