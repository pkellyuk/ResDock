using System.Runtime.InteropServices;

namespace ResDock;

static partial class Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    internal record struct PixelRect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        internal int Size;
        internal PixelRect Screen, Work;
        internal uint Flags;
    }

    [DllImport("user32")] static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] static extern bool SystemParametersInfoW(uint action, uint param, ref PixelRect area, uint flags);

    internal static nint MonitorOf(nint window) => MonitorFromWindow(window, 0);

    internal static (PixelRect Screen, PixelRect Work)? Area(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(monitor, ref info) ? (info.Screen, info.Work) : null;
    }

    internal static PixelRect? WindowBounds(nint h, bool visibleFrame = false)
    {
        if (visibleFrame && Frame(h, 9, out var frame, 16) == 0)
            return new(frame.Left, frame.Top, frame.Right, frame.Bottom);
        return GetWindowRect(h, out var r) ? new(r.Left, r.Top, r.Right, r.Bottom) : null;
    }

    internal static bool CoversScreen(nint window)
    {
        if (IsZoomed(window) || window == GetShellWindow() ||
            Area(MonitorOf(window)) is not { } display || WindowBounds(window, true) is not PixelRect frame) return false;
        var r = display.Screen;
        return frame.Left <= r.Left && frame.Top <= r.Top && frame.Right >= r.Right && frame.Bottom >= r.Bottom &&
            Obstructs(window, new System.Windows.Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
    }
    [DllImport("user32")] static extern bool IsZoomed(nint hwnd);
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    internal static bool SetArea(PixelRect rect, PixelRect? old = null)
    {
        // No profile write or global notification. Explorer would immediately
        // recreate the taskbar reservation on a broadcast WM_SETTINGCHANGE.
        const uint SPI_SETWORKAREA = 0x002f;
        if (!SystemParametersInfoW(SPI_SETWORKAREA, 0, ref rect, 0)) return false;
        if (old is not PixelRect prior) return true;

        EnumWindows((h, _) =>
        {
            if (!IsZoomed(h) || !Shell.IsWindowVisible(h) || IsIconic(h)) return true;
            if (DwmGetWindowAttribute(h, 14, out var cloak, 4) == 0 && cloak != 0) return true;
            if (WindowBounds(h, true) is not PixelRect frame || Math.Abs(frame.Bottom - prior.Bottom) > 1 ||
                Math.Abs(frame.Top - prior.Top) > 1 || Math.Abs(frame.Left - prior.Left) > 1 || Math.Abs(frame.Right - prior.Right) > 1)
                return true;
            if (WindowBounds(h) is not PixelRect raw) return true;
            // Preserve the invisible DWM resize border and the window's restore
            // rectangle. No activation, movement, z-order or owner reordering.
            const uint flags = 0x0002 | 0x0004 | 0x0010 | 0x0200 | 0x4000;
            SetWindowPos(h, 0, 0, 0, raw.Right - raw.Left, raw.Bottom - raw.Top + rect.Bottom - prior.Bottom, flags);
            return true;
        }, 0);
        return true;
    }
}

// Only reclaim an exact Windows 11 bottom taskbar reservation. Never substitute
// the entire monitor rectangle, which would erase other desktop app bars.
internal sealed class WorkAreaLease
{
    readonly Dictionary<nint, (Desktop.PixelRect Screen, int Bottom)> changes = [];

    internal static bool Matches(Desktop.PixelRect screen, Desktop.PixelRect work, Desktop.PixelRect bar) =>
        bar.Bottom == screen.Bottom && bar.Top == work.Bottom && bar.Top < bar.Bottom &&
        bar.Left <= work.Left && bar.Right >= work.Right && bar.Top > work.Top &&
        bar.Bottom - bar.Top <= (screen.Bottom - screen.Top) / 3;

    internal void Reclaim(nint hwnd)
    {
        var monitor = Desktop.MonitorOf(hwnd);
        if (Desktop.Area(monitor) is not { } info || info.Work.Bottom == info.Screen.Bottom) return;
        if (Desktop.WindowBounds(hwnd) is not { } bar || !Matches(info.Screen, info.Work, bar)) return;
        if (Desktop.SetArea(info.Work with { Bottom = info.Screen.Bottom }, info.Work))
            changes[monitor] = (info.Screen, info.Work.Bottom);
    }

    internal void Restore()
    {
        foreach (var (monitor, saved) in changes)
        {
            if (Desktop.Area(monitor) is not { } info || info.Screen != saved.Screen ||
                    info.Work.Bottom != saved.Screen.Bottom || info.Work.Top >= saved.Bottom) continue;
            Desktop.SetArea(info.Work with { Bottom = saved.Bottom }, info.Work);
        }
        changes.Clear();
    }
}
