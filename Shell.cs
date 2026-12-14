using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace ResDock;

internal static class Shell
{
    [DllImport("user32", CharSet = CharSet.Unicode)]
    internal static extern nint FindWindow(string cls, string? name = null);
    [DllImport("user32")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    internal static bool LeftDown => GetAsyncKeyState(1) < 0;
    [DllImport("user32")] static extern uint SendInput(uint count, Input[] input, int size);

    // Native INPUT includes a union as large as MOUSEINPUT on 64-bit Windows.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }

    static Input Press(ushort code, bool up = false) =>
        new() { Type = 1, Key = code, Flags = (up ? 2u : 0) | (code == 91 ? 1u : 0) };

    static bool ModifierDown => GetAsyncKeyState(16) < 0 || GetAsyncKeyState(17) < 0 ||
        GetAsyncKeyState(18) < 0 || GetAsyncKeyState(91) < 0 || GetAsyncKeyState(92) < 0;

    internal static void DismissPanel(nint panel)
    {
        // Escape only dismisses. A second Windows key could reopen Start.
        if (!ModifierDown && Desktop.GetForegroundWindow() == panel)
            SendInput(2, [Press(0x1B), Press(0x1B, true)], Marshal.SizeOf<Input>());
    }

    public static bool Shortcut(char key = '\0')
    {
        if (ModifierDown) return false;
        Input[] sequence = key == 0 ? [Press(91), Press(91, true)] :
            [Press(91), Press(key), Press(key, true), Press(91, true)];
        return SendInput((uint)sequence.Length, sequence, Marshal.SizeOf<Input>()) == sequence.Length;
    }

    public static bool OverflowVisible => IsWindowVisible(FindWindow("TopLevelWindowForOverflowXamlIsland"));

    [DllImport("user32", CharSet = CharSet.Unicode)]
    internal static extern nint FindWindowEx(nint parent, nint after, string cls, string? name);

    // Reacquire on every use so stale Explorer elements don't survive a shell restart.
    static bool InvokeChevron()
    {
        try
        {
            var handle = FindWindow("Shell_TrayWnd");
            if (handle == 0) return false;
            // Explorer keeps the XAML bridge alive even when the parent is hidden.
            // UI Automation omits that subtree when starting at the hidden parent.
            if (!IsWindowVisible(handle))
            {
                handle = FindWindowEx(handle, 0, "Windows.UI.Composition.DesktopWindowContentBridge", null);
                if (handle == 0) return false;
            }
            var bar = AutomationElement.FromHandle(handle);
            var candidates = bar.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.NormalButton"));
            foreach (AutomationElement item in candidates)
            {
                // Other notification icons can share the same class. Fail closed on unknown labels.
                if (item.Current.AutomationId != "SystemTrayIcon" ||
                    !item.Current.Name.Equals("Show hidden icons", StringComparison.OrdinalIgnoreCase) &&
                    !item.Current.Name.Equals("Show hidden icons Hide", StringComparison.OrdinalIgnoreCase)) continue;
                if (!item.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)) continue;
                ((InvokePattern)pattern).Invoke();
                return true;
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ElementNotAvailableException
                                    or UnauthorizedAccessException or ArgumentException)
        { }
        return false;
    }

    public static async Task<bool> ToggleOverflow()
    {
        bool before = OverflowVisible;
        if (!await Task.Run(InvokeChevron)) return false;
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(45);
            if (OverflowVisible != before) return true;
        }
        return false;
    }
}
