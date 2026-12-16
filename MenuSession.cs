using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace ResDock;

// WPF's menu capture alone can miss clicks on the desktop for a nonactivating
// tool window. Observe only left downs while this menu is open. Never eat input.
internal sealed class MenuSession
{
    readonly ContextMenu menu;
    readonly HwndSource source;
    readonly Desktop.PixelRect anchor;
    readonly LeftClickObserver clicks;
    const int EscapeId = 0x5244;
    readonly bool escape;
    [DllImport("user32")] static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint hwnd, int id);

    [StructLayout(LayoutKind.Sequential)]
    struct WindowPos
    {
        public nint Handle, After;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    internal static void Attach(ContextMenu menu)
    {
        if (PresentationSource.FromVisual(menu) is HwndSource source &&
            Desktop.WindowBounds(source.Handle) is { } rect)
            _ = new MenuSession(menu, source, rect);
    }

    MenuSession(ContextMenu menu, HwndSource source, Desktop.PixelRect rect)
    {
        this.menu = menu;
        this.source = source;
        anchor = rect;
        source.AddHook(Anchor);
        // A nonactivating dock leaves keyboard focus with the desktop or app.
        // Reserve only plain Escape for this popup's lifetime.
        escape = RegisterHotKey(source.Handle, EscapeId, 0x4000, 0x1B);
        clicks = new LeftClickObserver((x, y) =>
        {
            if (menu.IsOpen && !Inside(menu, x, y))
                menu.Dispatcher.InvokeAsync(() => menu.IsOpen = false, System.Windows.Threading.DispatcherPriority.Input);
        });
        menu.Closed += Closed;
        source.Disposed += Closed;
    }

    void Closed(object? sender, EventArgs e)
    {
        menu.Closed -= Closed;
        source.Disposed -= Closed;
        clicks.Dispose();
        if (!source.IsDisposed)
        {
            if (escape) UnregisterHotKey(source.Handle, EscapeId);
            source.RemoveHook(Anchor);
        }
    }

    static bool CloseDeepest(ItemsControl parent)
    {
        for (int i = 0; i < parent.Items.Count; i++)
        {
            if (parent.ItemContainerGenerator.ContainerFromIndex(i) is not MenuItem { IsSubmenuOpen: true } item) continue;
            if (!CloseDeepest(item)) item.IsSubmenuOpen = false;
            return true;
        }
        return false;
    }

    nint Anchor(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x0312 && w == EscapeId && menu.IsOpen)
        {
            handled = true;
            if (!CloseDeepest(menu)) menu.IsOpen = false;
            return 0;
        }
        // Let WPF choose the initial edge-aware position. Retain that point in
        // device pixels even if hover or a layout refresh remeasures the owner.
        if (msg == 0x0046 && l != 0 && menu.IsOpen) // WM_WINDOWPOSCHANGING
        {
            var pos = Marshal.PtrToStructure<WindowPos>(l);
            if ((pos.Flags & 2) != 0) return 0;
            pos.X = anchor.Left;
            pos.Y = anchor.Top;
            if (Desktop.Area(Desktop.MonitorOf(hwnd)) is { } info)
            {
                int width = (pos.Flags & 1) == 0 ? pos.Width : anchor.Right - anchor.Left;
                int height = (pos.Flags & 1) == 0 ? pos.Height : anchor.Bottom - anchor.Top;
                var area = info.Work;
                pos.X = Math.Max(area.Left, Math.Min(pos.X, area.Right - width));
                pos.Y = Math.Max(area.Top, Math.Min(pos.Y, area.Bottom - height));
            }
            Marshal.StructureToPtr(pos, l, false);
        }
        return 0;
    }

    static bool Inside(ItemsControl root, int x, int y)
    {
        if (PresentationSource.FromVisual(root) is HwndSource popup &&
            Desktop.WindowBounds(popup.Handle) is { } r && x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom)
            return true;
        for (int i = 0; i < root.Items.Count; i++)
            if (root.ItemContainerGenerator.ContainerFromIndex(i) is MenuItem { IsSubmenuOpen: true } item &&
               item.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement child &&
               PresentationSource.FromVisual(child) is HwndSource sub &&
               Desktop.WindowBounds(sub.Handle) is { } b &&
               ((x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom) || Inside(item, x, y)))
                return true;
        return false;
    }
}

// Scoped to the open popup. Never consume, store or replay mouse input.
internal sealed class LeftClickObserver(Action<int, int> onDown) : MouseHook((message, data) =>
{
    if (message == 0x0201) onDown(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
    return false;
}) { }

internal class MouseHook : IDisposable
{
    delegate nint MouseProc(int code, nint message, nint data);
    [DllImport("user32")] static extern nint SetWindowsHookExW(int id, MouseProc proc, nint module, uint thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);

    readonly MouseProc callback;
    nint hook;

    internal MouseHook(Func<int, nint, bool> consume)
    {
        callback = (code, message, data) =>
        {
            if (code >= 0 && consume((int)message, data)) return 1;
            return CallNextHookEx(0, code, message, data);
        };
        hook = SetWindowsHookExW(14, callback, GetModuleHandle(null), 0);
    }

    internal bool Installed => hook != 0;

    public void Dispose()
    {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
    }
}
