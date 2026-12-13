using System.Windows;
namespace ResDock;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || !Environment.Is64BitProcess)
        {
            MessageBox.Show("ResDock requires 64-bit Windows 11.");
            return 1;
        }
        if (args is [var helper, var owner, var key] && helper is ("--taskbar-helper" or "--desktop-helper") && int.TryParse(owner, out int pid))
        {
            try { return TaskbarGuard.Watch(pid, key, helper == "--desktop-helper"); } catch { return 9; }
        }
        if (args is ["--pin-probe", var id] && Guid.TryParse(id, out var probe)) return DropTest.Signal(probe);
        if (args is ["--discovery-test"]) return LanTest.Advertise().GetAwaiter().GetResult();
        if (args is ["--desktop-restore-test"]) return FileViewTest.Restore();
        if (args is ["--files-test"]) return FileViewTest.Run();
        if (args is ["--lan-test"]) return LanTest.Run().GetAwaiter().GetResult();
        if (args is ["--pin-test"]) return PinTest.Run();
        if (args is ["--app-test"]) return AppTest.Run();
        if (args is ["--area-test"]) return BehaviorTest.WorkArea();
        if (args is ["--behavior-test"]) return BehaviorTest.Run();
        if (args is ["--recovery-test"]) return BehaviorTest.Recovery();
        if (args is ["--guard-test-child"]) return BehaviorTest.GuardChild();
        if (args is ["--drop-test"]) return DropTest.Run();
        if (args.Contains("--tray-test")) return TrayTest().GetAwaiter().GetResult();
        using var mutex = new Mutex(true, @"Local\ResDock.Milestone1", out var first);
        using var request = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ResDock.ShowSettings");
        if (!first)
        {
            if (args.Length != 0) return 6;
            request.Set();
            return 0;
        }
        var app = new Application();
        var dock = args.Contains("--smoke") ? new DockWindow(new Pins(), new Preferences(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))) : new DockWindow();
        var listener = ThreadPool.RegisterWaitForSingleObject(request, (_, _) => dock.Dispatcher.InvokeAsync(dock.ShowSettings), null, Timeout.Infinite, false);
        dock.Closed += (_, _) => listener.Unregister(null);
        if (args.Contains("--smoke")) Smoke.Attach(app, dock);
        return app.Run(dock);
    }

    static async Task<int> TrayTest()
    {
        if (Shell.OverflowVisible) return 2;
        if (!await Shell.ToggleOverflow()) return 3;
        await Task.Delay(450);
        if (!Shell.OverflowVisible || !await Shell.ToggleOverflow()) return 4;
        await Task.Delay(450);
        return Shell.OverflowVisible ? 5 : 0;
    }
}
