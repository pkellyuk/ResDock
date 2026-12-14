using System.Windows;
using System.Windows.Interop;

namespace ResDock;

// Coordinates are relative to the monitor work area, in device-independent units.
internal sealed record FolderPlacement(string Monitor, double X, double Y, double Width, double Height)
{
    internal static string Key(string? path, Peer? peer) =>
        (peer?.Id ?? "local") + "|" + (path == null ? "~desktop" : Path.TrimEndingDirectorySeparator(path).ToUpperInvariant());

    internal Desktop.PixelRect Fit(Desktop.Display display, double minWidth, double minHeight)
    {
        var area = display.Work;
        double scale = display.Scale;
        int w = area.Right - area.Left, h = area.Bottom - area.Top;
        int width = (int)Math.Round(Math.Clamp(Width * scale, Math.Min(minWidth * scale, w), w));
        int height = (int)Math.Round(Math.Clamp(Height * scale, Math.Min(minHeight * scale, h), h));
        int left = area.Left + (int)Math.Round(Math.Clamp(X * scale, 0, w - width));
        int top = area.Top + (int)Math.Round(Math.Clamp(Y * scale, 0, h - height));
        return new(left, top, left + width, top + height);
    }
}

static partial class Desktop
{
    internal static void PositionFolder(nint handle, PixelRect bounds) =>
        SetWindowPos(handle, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top, 0x14); // preserve focus and stacking
}

internal partial class FileWindow
{
    // Tabs, split views and temporary drag navigation share one window.
    bool SingleFolder => right == null && left.Tabs.Count == 1;
    internal string PositionKey => FolderPlacement.Key(Active.Folder, Active.Device);

    internal void RememberPosition()
    {
        if (!SingleFolder || WindowState != WindowState.Normal || !IsVisible) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (Desktop.WindowBounds(handle) is not { } bounds ||
            Desktop.Area(Desktop.MonitorOf(handle)) is not { } area ||
            Desktop.Displays().FirstOrDefault(d => d.Screen == area.Screen) is not { } display) return;
        var position = new FolderPlacement(display.Key, (bounds.Left - area.Work.Left) / display.Scale,
            (bounds.Top - area.Work.Top) / display.Scale, (bounds.Right - bounds.Left) / display.Scale,
            (bounds.Bottom - bounds.Top) / display.Scale);
        var positions = dock.Library.Positions;
        var key = PositionKey;
        if (positions.GetValueOrDefault(key) == position) return;
        positions[key] = position;
        dock.SaveLibrary();
    }

    internal bool RestorePosition(string key)
    {
        if (!SingleFolder || WindowState != WindowState.Normal ||
            !dock.Library.Positions.TryGetValue(key, out var position) || position == null) return false;
        var screens = Desktop.Displays();
        var display = screens.FirstOrDefault(d => d.Key == position.Monitor) ?? screens.FirstOrDefault(d => d.Primary);
        if (display == null) return false;
        var bounds = position.Fit(display, MinWidth, MinHeight);
        if (!IsVisible)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            SourceInitialized += (_, _) => Desktop.PositionFolder(new WindowInteropHelper(this).Handle, bounds);
        }
        else Desktop.PositionFolder(new WindowInteropHelper(this).Handle, bounds);
        return true;
    }

    internal void ChangeFolderPosition(string? folder, Peer? peer)
    {
        if (!SingleFolder || !IsVisible || WindowState != WindowState.Normal) return;
        var key = FolderPlacement.Key(folder, peer);
        if (key == PositionKey) return;
        RememberPosition();
        RestorePosition(key);
    }

    nint FolderMoveEnded(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_EXITSIZEMOVE = 0x0232;
        if (message == WM_EXITSIZEMOVE) RememberPosition();
        return 0;
    }
}
