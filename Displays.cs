using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace ResDock;

static partial class Desktop
{
    internal record Display(string Name, PixelRect Screen, PixelRect Work, bool Primary, double Scale)
    {
        internal Rect Bounds => new(Work.Left / Scale, Work.Top / Scale, (Work.Right - Work.Left) / Scale, (Work.Bottom - Work.Top) / Scale);
        internal string Key => string.Concat(Name.Where(char.IsAsciiLetterOrDigit));
        internal bool Contains(Point p) => p.X >= Screen.Left && p.X < Screen.Right && p.Y >= Screen.Top && p.Y < Screen.Bottom;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ExtendedMonitor
    {
        public int Size;
        public PixelRect Screen, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }
    delegate bool DisplayCallback(nint monitor, nint dc, nint rect, nint data);
    [DllImport("user32")] static extern bool EnumDisplayMonitors(nint dc, nint clip, DisplayCallback cb, nint data);
    [DllImport("user32")] static extern bool GetMonitorInfoW(nint monitor, ref ExtendedMonitor info);
    [DllImport("shcore")] static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    internal static List<Display> Displays()
    {
        List<Display> displays = [];
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new ExtendedMonitor { Size = Marshal.SizeOf<ExtendedMonitor>() };
            if (!GetMonitorInfoW(monitor, ref info)) return true;
            double scale = GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96d : 1;
            displays.Add(new(info.Name, info.Screen, info.Work, (info.Flags & 1) != 0, scale));
            return true;
        }, 0);
        return displays;
    }
    internal static void FitOverlay(nint hwnd, PixelRect r) =>
        SetWindowPos(hwnd, 1, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x10);
}

internal sealed partial class FileSession
{
    readonly List<ThisPcIcon> additional = [];
    internal IEnumerable<ThisPcIcon> Boards => desktopIcon == null ? [] : additional.Prepend(desktopIcon);
    void MonitorChange(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        ResetWorkspace();
        UpdateMonitors();
    });
    void UpdateMonitors()
    {
        if (desktopIcon?.IsLoaded != true) return;
        var screens = Desktop.Displays().Where(s => !s.Primary).ToArray();
        foreach (var board in additional.ToArray())
        {
            if (screens.Any(s => s.Key == board.Display?.Key)) continue;
            additional.Remove(board);
            board.Close();
        }
        foreach (var display in screens)
        {
            var existing = additional.FirstOrDefault(b => b.Display?.Key == display.Key);
            if (existing != null) { existing.SetDisplay(display); continue; }
            var board = new ThisPcIcon(this, display: display);
            additional.Add(board);
            board.Closed += (_, _) => additional.Remove(board);
            board.Show();
        }
    }

    void StartMonitors()
    {
        SystemEvents.DisplaySettingsChanged += MonitorChange;
        UpdateMonitors();
    }
    void StopMonitors()
    {
        SystemEvents.DisplaySettingsChanged -= MonitorChange;
        foreach (var board in additional.ToArray()) board.Close();
    }

    internal ThisPcIcon? AtPointer()
    {
        var point = Desktop.Pointer();
        return additional.FirstOrDefault(b => b.Display?.Contains(point) == true) ?? desktopIcon;
    }
}

internal partial class ThisPcIcon
{
    internal Desktop.Display? Display { get; private set; }
    internal void SetDisplay(Desktop.Display display)
    {
        Display = display;
        ResizeBoard();
        if (IsLoaded) Desktop.FitOverlay(new WindowInteropHelper(this).Handle, display.Work);
    }

    internal void MovePortalHere(FolderPortal portal, ThisPcIcon source)
    {
        var p = PointFromScreen(Desktop.Pointer());
        var moved = new FolderPortal(this, dock, portal.Layout with { X = p.X - 60, Y = p.Y - 20 });
        Board.Children.Add(moved);
        if (SavePortals()) source.RemovePortal(portal);
        else Board.Children.Remove(moved);
    }
}
