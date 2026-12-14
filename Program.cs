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
        if (args is ["--component-v1", "files" or "desktop" or "transfer", var testParent, var testPipe, var testRoot] && int.TryParse(testParent, out int testId))
            return FileSession.Run(args[1], testId, testPipe, testRoot);
        if (args is ["--component-v1", "files" or "transfer" or "desktop", var parent, var channel] && int.TryParse(parent, out int ownerId))
            return FileSession.Run(args[1], ownerId, channel);
        if (args is [var helper, var owner, var key] && helper is ("--taskbar-helper" or "--desktop-helper") && int.TryParse(owner, out int pid))
        {
            try { return TaskbarGuard.Watch(pid, key, helper == "--desktop-helper"); } catch { return 9; }
        }
        if (args is ["--pin-probe", var id] && Guid.TryParse(id, out var probe)) return DropTest.Signal(probe);
        if (args is ["--discovery-test"]) return LanTest.Advertise().GetAwaiter().GetResult();
        if (args is ["--desktop-restore-test"]) return FileViewTest.Restore();
        if (args is ["--start-test"]) return FileViewTest.StartMenu();
        if (args is ["--workspace-test"]) return WorkspaceTest.Run();
        if (args is ["--supervisor-test"]) return ComponentTest.Supervisor();
        if (args is ["--exit-test"]) return ExitTest.Run();
        if (args is ["--exit-test-child", var exitRoot]) return ExitTest.Child(exitRoot);
        if (args is ["--widget-test"]) return WidgetTest.Run();
        if (args is ["--large-folder-test"]) return ComponentTest.LargeFolder().GetAwaiter().GetResult();
        if (args is ["--component-test"]) return ComponentTest.Run().GetAwaiter().GetResult();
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
        if (!args.Contains("--smoke"))
        {
            try { Maintenance.Backup(Maintenance.Root); }
            catch (Exception ex) { Health.Log("dock", "backup failed " + ex.GetType().Name); }
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        bool safe = !args.Contains("--smoke") && (args.Contains("--safe") || Health.SafeStart());
        var dock = args.Contains("--smoke") ? new DockWindow(new Pins(), new Preferences(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()))) : new DockWindow(new Pins(), safe: safe);
        using var health = Health.Watch("dock", app.Dispatcher);
        var listener = ThreadPool.RegisterWaitForSingleObject(request, (_, _) => dock.Dispatcher.InvokeAsync(dock.ShowSettings), null, Timeout.Infinite, false);
        dock.Closed += (_, _) => listener.Unregister(null);
        if (args.Contains("--smoke")) Smoke.Attach(app, dock);
        var code = app.Run(dock);
        dock.WaitForShutdown();
        if (!args.Contains("--smoke")) Health.Started();
        return code;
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
