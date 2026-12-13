global using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ResDock;

record AppWindow(nint Handle, uint Pid, string Path, string Title);
record Usage(double? Cpu, long Bytes, int Count);
record Snapshot(List<AppWindow> Windows, Dictionary<string, Usage> Stats, long Ram);

static partial class Desktop
{
    internal delegate void ForegroundHandler(nint hook, uint type, nint hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32")] internal static extern nint SetWinEventHook(uint min, uint max, nint module, ForegroundHandler handler, uint pid, uint thread, uint flags);
    [DllImport("user32")] internal static extern bool UnhookWinEvent(nint hook);
    delegate bool Visitor(nint hwnd, nint data);
    [DllImport("user32")] static extern bool EnumWindows(Visitor callback, nint data);
    [DllImport("user32")] static extern nint GetWindow(nint hwnd, int cmd);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder text, int max);
    [DllImport("user32")] static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32")] static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int size);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] static extern bool ShowWindowAsync(nint hwnd, int cmd);
    [DllImport("user32")] static extern bool IsIconic(nint hwnd);
    [DllImport("kernel32")] static extern nint OpenProcess(int access, bool inherit, uint pid);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(nint handle, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx([In, Out] long[] data);
    [DllImport("shell32", CharSet = CharSet.Unicode)]
    static extern nint SHGetFileInfo(string path, int attr, out FileInfoNative info, int size, uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfoNative
    {
        public nint Icon;
        public int Index, Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
    }

    public static ImageSource? Icon(string path)
    {
        SHGetFileInfo(path, 0, out var info, Marshal.SizeOf<FileInfoNative>(), 0x100);
        if (info.Icon == 0) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DestroyIcon(info.Icon); }
    }

    public static long TotalRam()
    {
        long[] data = new long[8];
        data[0] = 64;
        return GlobalMemoryStatusEx(data) ? data[1] : 0;
    }

    // Raise even an already-topmost dock above other floating windows.
    // HWND_TOPMOST with SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE keeps focus for the group.
    internal static void RaiseDock(nint hwnd) => SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x13);

    public static void NoActivate(nint hwnd) =>
        SetWindowLongW(hwnd, -20, GetWindowLongW(hwnd, -20) | 0x08000080);

    public static string? Executable(uint pid)
    {
        var process = OpenProcess(0x1000, false, pid);
        if (process == 0) return null;
        try
        {
            int size = 1024;
            var path = new StringBuilder(size);
            return QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : null;
        }
        finally { CloseHandle(process); }
    }

    public static List<AppWindow> Enumerate(bool includeCloaked = false)
    {
        List<AppWindow> windows = [];
        EnumWindows((h, _) =>
        {
            if (!Shell.IsWindowVisible(h)) return true;
            int style = GetWindowLongW(h, -20);
            if ((style & 0x40000) == 0 && ((style & 0x08000080) != 0 || GetWindow(h, 4) != 0)) return true;
            if (!includeCloaked && DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            var title = new StringBuilder(512);
            if (GetWindowText(h, title, title.Capacity) == 0) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (pid != Environment.ProcessId && Executable(pid) is string path)
            {
                if (Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                    path = FrameApp(h, pid) ?? path;
                windows.Add(new(h, pid, path, title.ToString()));
            }
            return true;
        }, 0);
        return windows;
    }

    [DllImport("user32", SetLastError = true)]
    static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    internal static bool RequestClose(AppWindow target)
    {
        // Address the original top-level frame, including for hosted apps.
        // WM_CLOSE lets the application prompt for saves or veto the request.
        const uint WM_CLOSE = 0x0010;
        GetWindowThreadProcessId(target.Handle, out var pid);
        if (pid == 0 || pid != target.Pid || !Shell.IsWindowVisible(target.Handle)) return false;
        if (DwmGetWindowAttribute(target.Handle, 14, out int cloaked, 4) == 0 && cloaked != 0) return false;
        if (Desktop.IsPackage(target.Path) &&
            !string.Equals(FrameApp(target.Handle, pid) ?? ProcessApp(pid), target.Path, StringComparison.OrdinalIgnoreCase)) return false;
        return PostMessageW(target.Handle, WM_CLOSE, 0, 0);
    }

    public static bool Activate(AppWindow target, bool minimize)
    {
        var h = target.Handle;
        GetWindowThreadProcessId(h, out var pid);
        if (pid != target.Pid || !Shell.IsWindowVisible(h)) return false;
        if (minimize && !IsIconic(h)) return ShowWindowAsync(h, 6);
        if (IsIconic(h)) ShowWindowAsync(h, 9);
        return SetForegroundWindow(h);
    }
}

class Sampler
{
    readonly Dictionary<(int, long), TimeSpan> previous = [];
    long last, refreshLinks;
    string[] linkPaths = [];
    Dictionary<string, string> targets = [];
    public static double Percent(double seconds, double elapsed, int cores) =>
        Math.Clamp(100 * seconds / (elapsed * cores), 0, 100);

    public Snapshot Read(string[] pins)
    {
        var links = pins.Where(p => p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!links.SequenceEqual(linkPaths) || Environment.TickCount64 >= refreshLinks)
        {
            targets = WindowsPins.MeterTargets(links);
            linkPaths = links;
            refreshLinks = Environment.TickCount64 + 30000;
        }
        var windows = Desktop.Enumerate();
        var comparer = StringComparer.OrdinalIgnoreCase;
        // A packaged desktop app may own its HWND directly. Use its package
        // identity only when represented by a package pin.
        var packagesPinned = pins.Where(Desktop.IsPackage).ToHashSet(comparer);
        if (packagesPinned.Count > 0)
        {
            for (int i = 0; i < windows.Count; i++)
            {
                var w = windows[i];
                if (!Desktop.IsPackage(w.Path) && Desktop.ProcessApp(w.Pid) is string id && packagesPinned.Contains(id))
                    windows[i] = w with { Path = id };
            }
        }
        var paths = pins.Where(Pins.IsApp).Concat(targets.Values).Concat(windows.Select(w => w.Path)).ToHashSet(comparer);
        bool packages = paths.Any(Desktop.IsPackage);
        var names = paths.Select(Path.GetFileNameWithoutExtension).ToHashSet(comparer);
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(last, now).TotalSeconds;
        last = now;
        var live = new HashSet<(int, long)>();
        var stats = new Dictionary<string, Usage>(comparer);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
                try
                {
                    var path = packages ? Desktop.ProcessApp((uint)p.Id) : null;
                    if (path == null || !paths.Contains(path))
                    {
                        if (!names.Contains(p.ProcessName)) continue;
                        path = Desktop.Executable((uint)p.Id);
                        if (path == null || !paths.Contains(path)) continue;
                    }
                    var id = (p.Id, p.StartTime.Ticks);
                    var cpu = p.TotalProcessorTime;
                    var memory = p.WorkingSet64;
                    var u = stats.GetValueOrDefault(path) ?? new Usage(null, 0, 0);
                    double? percent = u.Cpu;
                    if (previous.TryGetValue(id, out var old))
                        percent = (percent ?? 0) + Percent((cpu - old).TotalSeconds, elapsed, Environment.ProcessorCount);
                    previous[id] = cpu;
                    live.Add(id);
                    stats[path] = new(percent, memory + u.Bytes, u.Count + 1);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception
                                             or NotSupportedException or ArgumentException)
                { }
        }
        foreach (var key in previous.Keys.Where(k => !live.Contains(k)).ToArray()) previous.Remove(key);
        foreach (var (link, target) in targets)
            if (stats.TryGetValue(target, out var usage)) stats[link] = usage;
        return new(windows, stats, Desktop.TotalRam());
    }
}
