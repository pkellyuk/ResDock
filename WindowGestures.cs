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

public partial class DockWindow
{
    long? cornerSince;
    AppWindow? moving;
    Desktop.PixelRect? snapArea;

    void CheckGestures()
    {
        if ((!options.SnapEdges && !options.HotCorner) || settings != null || openMenus != 0 || dragging != null)
        {
            moving = null;
            snapArea = null;
            cornerSince = null;
            return;
        }
        var pointer = Desktop.Pointer();
        if (!Shell.LeftDown)
        {
            if (moving != null && snapArea is { } target && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                _ = Desktop.Place(moving, target);
            moving = null;
            snapArea = null;
            if (!options.HotCorner) return;
            var corner = chosen?.Screen ?? new Desktop.PixelRect();
            if (pointer.X >= corner.Left && pointer.X < corner.Left + 4 && pointer.Y >= corner.Top && pointer.Y < corner.Top + 4)
            {
                cornerSince ??= Environment.TickCount64;
                if (Environment.TickCount64 - cornerSince > 550)
                {
                    cornerSince = long.MaxValue;
                    Overview();
                }
            }
            else cornerSince = null;
            return;
        }
        cornerSince = null;
        snapArea = null;
        if (!options.SnapEdges || !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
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
