using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;

namespace ResDock;

static partial class Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    struct GuiState
    {
        internal int Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, Moving, Caret;
        internal PixelRect CaretArea;
    }
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint thread, ref GuiState state);
    internal static nint MovingWindow()
    {
        GuiState state = new() { Size = Marshal.SizeOf<GuiState>() };
        return GetGUIThreadInfo(0, ref state) && (state.Flags & 2) != 0 ? state.Moving : 0;
    }
}

internal enum CornerAction { Off, ZoomOut, FitWorkspace, TaskManager, Overview, TaskView }

internal sealed class CornerTracker
{
    int current = -1;
    long since;
    bool fired;

    internal void Reset() => current = -1;

    internal static int Hit(Desktop.PixelRect screen, Point p)
    {
        int x = p.X < screen.Left || p.X >= screen.Right ? -1 :
            p.X < screen.Left + 4 ? 0 : p.X >= screen.Right - 4 ? 1 : -1;
        int y = p.Y < screen.Top || p.Y >= screen.Bottom ? -1 :
            p.Y < screen.Top + 4 ? 0 : p.Y >= screen.Bottom - 4 ? 2 : -1;
        return x < 0 || y < 0 ? -1 : x + y;
    }

    internal static CornerAction ActionAt(DockOptions options, int corner) => corner switch
    {
        0 => options.TopLeft, 1 => options.TopRight,
        2 => options.BottomLeft, 3 => options.BottomRight, _ => CornerAction.Off
    };

    internal CornerAction Update(DockOptions options, Desktop.PixelRect screen, Point p, long now)
    {
        var corner = Hit(screen, p);
        if (corner < 0) { Reset(); return CornerAction.Off; }
        if (current != corner)
        {
            current = corner;
            since = now;
            fired = false;
        }
        if (fired || now - since < 550) return CornerAction.Off;
        fired = true;
        return ActionAt(options, current);
    }
}

public partial class DockWindow
{
    readonly CornerTracker corners = new();

    void CheckCorners()
    {
        if (!options.HasCorners || settings != null || openMenus != 0 || dragging != null || Shell.LeftDown)
        {
            corners.Reset();
            return;
        }
        var screen = chosen?.Screen ?? Desktop.Area(Desktop.MonitorOf(dockHandle))?.Screen;
        if (screen == null) { corners.Reset(); return; }
        var action = corners.Update(options, screen.Value, Desktop.Pointer(), Environment.TickCount64);
        switch (action)
        {
            case CornerAction.ZoomOut:
            case CornerAction.FitWorkspace:
                ToggleLocalOverview(Desktop.GetForegroundWindow(), action);
                break;
            case CornerAction.TaskManager: LaunchTaskManager(); break;
            case CornerAction.Overview: Overview(); break;
            case CornerAction.TaskView: Shell.Shortcut('\t'); break;
        }
    }

    AppWindow? moving;
    Desktop.PixelRect? snapArea;

    void CheckGestures()
    {
        if (!options.SnapEdges || settings != null || openMenus != 0 || dragging != null)
        {
            moving = null;
            snapArea = null;
            return;
        }
        var pointer = Desktop.Pointer();
        if (!Shell.LeftDown)
        {
            if (moving != null && snapArea is { } target && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                _ = Desktop.Place(moving, target);
            moving = null;
            snapArea = null;
            return;
        }
        snapArea = null;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        var handle = Desktop.MovingWindow();
        moving = Latest?.Windows.FirstOrDefault(w => w.Handle == handle);
        if (moving == null || Desktop.Displays().FirstOrDefault(d => d.Contains(pointer)) is not { } display) return;
        var area = display.Work;
        double edge = 22 * display.Scale;
        if (pointer.X >= area.Left + edge && pointer.X < area.Right - edge) return;
        double x = pointer.X < area.Left + edge ? 0 : .5;
        bool top = pointer.Y < area.Top + 2 * edge, bottom = pointer.Y > area.Bottom - 2 * edge;
        snapArea = Desktop.Fit(area, x, bottom ? .5 : 0, .5, top || bottom ? .5 : 1);
    }
}
