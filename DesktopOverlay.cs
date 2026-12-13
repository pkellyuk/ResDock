using System.Windows;
using System.Windows.Interop;

namespace ResDock;

static partial class Desktop
{
    internal static (nint Handle, uint Pid) IconView()
    {
        GetWindowThreadProcessId(GetShellWindow(), out var explorer);
        nint view = 0;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != explorer) return true;
            var shell = Shell.FindWindowEx(h, 0, "SHELLDLL_DefView", null);
            if (shell != 0) view = Shell.FindWindowEx(shell, 0, "SysListView32", "FolderView");
            return view == 0;
        }, 0);
        return (view, explorer);
    }

    internal static void Lower(nint handle) => SetWindowPos(handle, 1, 0, 0, 0, 0, 0x13);
}

// Only restore the exact Explorer view we hid. Never toggle Explorer preferences.
internal sealed class DesktopIcons : IDisposable
{
    (nint Handle, uint Pid) hidden;
    internal void Hide()
    {
        var view = Desktop.IconView();
        if (view.Handle == 0 || !Shell.IsWindowVisible(view.Handle)) return;
        hidden = view;
        Desktop.SetBarVisible(view.Handle, false);
    }
    public void Dispose()
    {
        if (hidden.Handle != 0 && Desktop.IconView() == hidden)
            Desktop.SetBarVisible(hidden.Handle, true);
    }
}
