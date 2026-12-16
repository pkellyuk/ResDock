using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace ResDock;

internal sealed class MiddleClicks(uint interval, int width, int height)
{
    (int X, int Y, uint Time)? first;
    bool consumed;

    internal void Reset() => first = null;

    internal bool Down(int x, int y, uint time)
    {
        consumed = first is { } p && unchecked(time - p.Time) <= interval &&
            Math.Abs(x - p.X) * 2 <= width && Math.Abs(y - p.Y) * 2 <= height;
        first = consumed ? null : (x, y, time);
        return consumed;
    }

    internal bool Up()
    {
        bool result = consumed;
        consumed = false;
        return result;
    }
}

static partial class Desktop
{
    [DllImport("user32")] static extern uint GetDoubleClickTime();
    [DllImport("user32", EntryPoint = "GetSystemMetrics")] static extern int MouseMetric(int index);

    internal static void ListenForOverview(CancellationToken stop, Action toggle)
    {
        // Keep the low-level hook responsive even while the UI loads thumbnails.
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var registration = stop.Register(() => dispatcher.BeginInvokeShutdown(DispatcherPriority.Send));
        var clicks = new MiddleClicks(GetDoubleClickTime(), MouseMetric(36), MouseMetric(37));
        using var hook = new MouseHook((message, data) =>
        {
            if (message == 0x0200 || stop.IsCancellationRequested) return false;
            // MSLLHOOKSTRUCT.flags: ignore injected clicks.
            if ((Marshal.ReadInt32(data, 12) & 1) != 0) return false;
            switch (message)
            {
                case 0x0207: // WM_MBUTTONDOWN
                    if (!clicks.Down(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4),
                        unchecked((uint)Marshal.ReadInt32(data, 16)))) return false;
                    toggle();
                    return true;
                case 0x0208: // WM_MBUTTONUP
                    return clicks.Up();
                default:
                    clicks.Reset();
                    return false;
            }
        });
        if (hook.Installed) Dispatcher.Run();
    }

    internal static AppWindow? ActivationTarget(nint handle)
    {
        GetWindowThreadProcessId(handle, out var pid);
        return pid == 0 ? null : new(handle, pid, "", "");
    }
}

public partial class DockWindow
{
    CancellationTokenSource? middleListener;
    AppWindow? overviewReturn;

    void SetMiddleOverview(bool enabled)
    {
        if (!enabled)
        {
            middleListener?.Cancel();
            middleListener?.Dispose();
            middleListener = null;
            return;
        }
        if (middleListener != null) return;
        middleListener = new();
        var token = middleListener.Token;
        var thread = new Thread(() => Desktop.ListenForOverview(token, () =>
            Dispatcher.InvokeAsync(() =>
            {
                if (!token.IsCancellationRequested) ToggleLocalOverview(Desktop.GetForegroundWindow());
            }))) { IsBackground = true, Name = "ResDock middle button" };
        thread.Start();
    }

    internal void ToggleLocalOverview(nint source, CornerAction? corner = null)
    {
        if (overview != null)
        {
            if (overviewReturn != null) Desktop.Activate(overviewReturn, false);
            overview.Close();
            return;
        }
        if (components?.Enabled is { DesktopOverlay: true, ZoomDesktop: true })
        {
            components.ToggleWorkspace(corner);
            return;
        }
        var foreground = Desktop.ActivationTarget(source);
        Overview();
        if (overview == null) return;
        overviewReturn = foreground;
        overview.Closed += (_, _) => overviewReturn = null;
    }
}
