using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
namespace ResDock;

// Only the helper touches Explorer. Holding an owner process handle covers crashes.
internal sealed class TaskbarGuard : IDisposable
{
    readonly EventWaitHandle stop, ready, tray;
    public async Task ExposeTray()
    {
        tray.Set();
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(50);
            if (Shell.IsWindowVisible(Shell.FindWindow("Shell_TrayWnd"))) { await Task.Delay(170); return; }
        }
    }
    readonly Process helper;
    public TaskbarGuard(bool desktop = false)
    {
        string key = @"Local\ResDock-" + Guid.NewGuid().ToString("N");
        stop = new(false, EventResetMode.ManualReset, key);
        ready = new(false, EventResetMode.ManualReset, key + "-ready");
        tray = new(false, EventResetMode.AutoReset, key + "-tray");
        helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            ArgumentList = { desktop ? "--desktop-helper" : "--taskbar-helper", Environment.ProcessId.ToString(), key }
        })!;
        if (!ready.WaitOne(4000))
        {
            Dispose();
            throw new IOException("The recovery helper could not start.");
        }
    }
    public void Dispose()
    {
        stop.Set();
        helper.WaitForExit(2500);
        helper.Dispose();
        ready.Dispose();
        tray.Dispose();
        stop.Dispose();
    }
    public static int Watch(int pid, string key, bool desktop = false)
    {
        using var owner = Process.GetProcessById(pid);
        if (owner.HasExited || owner.MainModule?.FileName != Environment.ProcessPath) return 9;
        using var stop = EventWaitHandle.OpenExisting(key);
        using var ready = EventWaitHandle.OpenExisting(key + "-ready");
        using var tray = EventWaitHandle.OpenExisting(key + "-tray");
        if (desktop)
        {
            using var icons = new DesktopIcons();
            while (!owner.HasExited && !stop.WaitOne(0))
            {
                icons.Hide();
                ready.Set();
                if (stop.WaitOne(500)) break;
            }
            return 0;
        }
        long resume = 0;
        using var lease = new TaskbarLease();
        while (!owner.HasExited && !stop.WaitOne(0))
        {
            if (tray.WaitOne(0))
            {
                lease.Restore(temporary: true);
                resume = Environment.TickCount64 + 5500;
            }
            if (resume == 0 || (Environment.TickCount64 >= resume && !Shell.OverflowVisible))
            {
                resume = 0;
                lease.Suppress();
            }
            ready.Set();
            if (stop.WaitOne(220)) break;
        }
        return 0;
    }
}

internal sealed class TaskbarLease : IDisposable
{
    readonly HashSet<(nint Handle, uint Pid)> changed = [];
    readonly WorkAreaLease workArea = new();
    public void Suppress()
    {
        var current = Desktop.Taskbars();
        if (current.Count == 0) return;
        changed.IntersectWith(current);
        foreach (var bar in current)
        {
            if (Shell.IsWindowVisible(bar.Handle))
            {
                changed.Add(bar);
                Desktop.SetBarVisible(bar.Handle, false);
            }
            if (changed.Contains(bar) && !Shell.IsWindowVisible(bar.Handle))
                workArea.Reclaim(bar.Handle);
        }
    }
    public void Dispose() => Restore();
    public void Restore(bool temporary = false)
    {
        if (!temporary) workArea.Restore();
        if (changed.Count == 0) return;
        for (int attempt = 0; attempt < 15; attempt++)
        {
            var present = Desktop.Taskbars();
            bool pending = false;
            foreach (var bar in changed)
                if (present.Contains(bar) && !Shell.IsWindowVisible(bar.Handle))
                {
                    Desktop.SetBarVisible(bar.Handle, true);
                    pending = true;
                }
            if (!pending && attempt > 0) break;
            Thread.Sleep(65);
        }
    }
}

static partial class Desktop
{
    [DllImport("user32")] static extern nint GetShellWindow();
    internal static HashSet<(nint Handle, uint Pid)> Taskbars()
    {
        HashSet<(nint, uint)> bars = [];
        GetWindowThreadProcessId(GetShellWindow(), out uint shell);
        if (shell == 0) return bars;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != shell) return true;
            var cls = new StringBuilder(64);
            GetClassName(h, cls, 64);
            if (cls.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") bars.Add((h, pid));
            return true;
        }, 0);
        return bars;
    }
    internal static void SetBarVisible(nint h, bool visible) => ShowWindowAsync(h, visible ? 8 : 0);
}
