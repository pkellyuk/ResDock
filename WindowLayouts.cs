using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ResDock;

internal record WindowSlot(string Path, string Title, string Display, double X, double Y, double Width, double Height);
internal record WindowLayout(string Name, WindowSlot[] Slots, FileWorkspace? Files = null, PinOverlay.Layout? Groups = null);

static partial class Desktop
{
    internal static bool StillOwned(AppWindow app)
    {
        GetWindowThreadProcessId(app.Handle, out var pid);
        return pid == app.Pid && pid != 0;
    }

    internal static PixelRect Fit(PixelRect area, double x, double y, double width, double height)
    {
        int w = area.Right - area.Left, h = area.Bottom - area.Top;
        int targetWidth = Math.Clamp((int)(width * w), Math.Min(240, w), w);
        int targetHeight = Math.Clamp((int)(height * h), Math.Min(140, h), h);
        int left = Math.Clamp(area.Left + (int)(x * w), area.Left, area.Right - targetWidth);
        int top = Math.Clamp(area.Top + (int)(y * h), area.Top, area.Bottom - targetHeight);
        return new(left, top, left + targetWidth, top + targetHeight);
    }
    internal static async Task<bool> Place(AppWindow app, PixelRect r)
    {
        if (!StillOwned(app)) return false;
        if (IsZoomed(app.Handle) || IsIconic(app.Handle))
        {
            ShowWindowAsync(app.Handle, 9);
            await Task.Delay(150);
        }
        return StillOwned(app) && SetWindowPos(app.Handle, 0, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x4014);
    }
    internal static WindowSlot? Slot(AppWindow app, IEnumerable<Display> displays)
    {
        if (IsIconic(app.Handle) || !StillOwned(app) || WindowBounds(app.Handle) is not { } bounds) return null;
        var screen = Area(MonitorOf(app.Handle));
        var monitor = displays.FirstOrDefault(d => d.Screen == screen?.Screen);
        if (monitor == null) return null;
        var area = monitor.Work;
        double w = area.Right - area.Left, h = area.Bottom - area.Top;
        return new(app.Path, app.Title, monitor.Key, (bounds.Left - area.Left) / w, (bounds.Top - area.Top) / h,
            (bounds.Right - bounds.Left) / w, (bounds.Bottom - bounds.Top) / h);
    }
}

internal partial class WindowOverview
{
    static string Presets => Path.Combine(Maintenance.Root, "layouts.json");
    internal static WindowLayout[] Saved()
    {
        try { if (File.Exists(Presets)) return JsonSerializer.Deserialize<WindowLayout[]>(File.ReadAllText(Presets)) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }

    void SaveLayout()
    {
        var name = Microsoft.VisualBasic.Interaction.InputBox("Save visible windows and the saved Files workspace as", "Window layout").Trim();
        if (name.Length == 0) return;
        try
        {
            var displays = Desktop.Displays();
            var slots = cards.Select(c => Desktop.Slot(c.App, displays)).OfType<WindowSlot>().ToArray();
            var next = Saved().Where(l => !l.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                .Append(new WindowLayout(name, slots, FilesLibrary.Load().Saved, dock.CaptureGroups()));
            Directory.CreateDirectory(Maintenance.Root);
            File.WriteAllText(Presets + ".tmp", JsonSerializer.Serialize(next));
            File.Move(Presets + ".tmp", Presets, true);
            Foot.Text = $"Saved {slots.Length} windows · {name}";
        }
        catch (Exception ex) { Foot.Text = ex.Message; }
    }
    async void RestoreLayout(WindowLayout layout)
    {
        var remaining = Desktop.Enumerate().ToList();
        var displays = Desktop.Displays();
        int applied = 0;
        foreach (var slot in layout.Slots)
        {
            var app = remaining.Where(w => string.Equals(w.Path, slot.Path, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(w => w.Title == slot.Title).FirstOrDefault();
            if (app == null) continue;
            remaining.Remove(app);
            var monitor = displays.FirstOrDefault(d => d.Key == slot.Display) ?? displays.FirstOrDefault(d => d.Primary);
            if (monitor != null && await Desktop.Place(app, Desktop.Fit(monitor.Work, slot.X, slot.Y, slot.Width, slot.Height))) applied++;
        }
        if (layout.Files != null) dock.RestoreFiles(layout.Name);
        Foot.Text = $"Restored {applied} of {layout.Slots.Length} windows · {layout.Name}";
    }
    void Layouts(object sender, RoutedEventArgs e)
    {
        var menu = DockWindow.FileMenu((Button)sender);
        DockWindow.Add(menu, "Save visible layout…", SaveLayout);
        DockWindow.Add(menu, "Clear dock focus", () => dock.FocusApps(null));
        foreach (var layout in Saved())
        {
            DockWindow.Add(menu, "Restore " + layout.Name, () => RestoreLayout(layout));
            DockWindow.Add(menu, "Focus on " + layout.Name, () => dock.FocusApps(layout));
            if (layout.Groups != null)
                DockWindow.Add(menu, "Use dock groups from " + layout.Name, () =>
                {
                    try { dock.ApplyGroups(layout.Groups); Foot.Text = "Applied groups · " + layout.Name; }
                    catch (Exception ex) { Foot.Text = ex.Message; }
                });
        }
        dock.ShowDockMenu(menu, "Layouts");
    }

    async void TileAll(object sender, RoutedEventArgs e)
    {
        if (cards.Count == 0 || Desktop.Area(Desktop.MonitorOf(new System.Windows.Interop.WindowInteropHelper(this).Handle)) is not { } area) return;
        var windows = cards.Select(c => c.App).ToArray();
        int columns = (int)Math.Ceiling(Math.Sqrt(windows.Length)), rows = (int)Math.Ceiling(windows.Length / (double)columns);
        for (int i = 0; i < windows.Length; i++)
            await Desktop.Place(windows[i], Desktop.Fit(area.Work, i % columns / (double)columns, (i / columns) / (double)rows, 1d / columns, 1d / rows));
        Close();
    }
    static string ZoneFile => Path.Combine(Maintenance.Root, "zones.json");
    static WindowSlot[] Zones()
    {
        try { if (File.Exists(ZoneFile)) return JsonSerializer.Deserialize<WindowSlot[]>(File.ReadAllText(ZoneFile)) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }
    void SnapMenu(FrameworkElement anchor, AppWindow app)
    {
        var menu = DockWindow.FileMenu(anchor);
        if (Desktop.Area(Desktop.MonitorOf(app.Handle)) is not { } area) return;
        void Zone(string title, double x, double y, double w, double h) =>
            DockWindow.Add(menu, title, async () => { await Desktop.Place(app, Desktop.Fit(area.Work, x, y, w, h)); Close(); });
        Zone("Left half", 0, 0, .5, 1);
        Zone("Right half", .5, 0, .5, 1);
        Zone("Left two thirds", 0, 0, 2d / 3, 1);
        Zone("Right third", 2d / 3, 0, 1d / 3, 1);
        Zone("Centre", .12, .1, .76, .8);
        DockWindow.Add(menu, "Save window bounds as zone…", () =>
        {
            if (Desktop.Slot(app, Desktop.Displays()) is not { } slot) return;
            string name = Microsoft.VisualBasic.Interaction.InputBox("Name this snapping zone", "ResDock").Trim();
            if (name.Length == 0) return;
            try
            {
                var zones = Zones().Where(z => !z.Title.Equals(name, StringComparison.OrdinalIgnoreCase))
                    .Append(slot with { Title = name, Path = "", Display = "" }).TakeLast(12);
                Directory.CreateDirectory(Maintenance.Root);
                File.WriteAllText(ZoneFile + ".tmp", JsonSerializer.Serialize(zones));
                File.Move(ZoneFile + ".tmp", ZoneFile, true);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Snap zones"); }
        });
        foreach (var zone in Zones()) Zone(zone.Title, zone.X, zone.Y, zone.Width, zone.Height);
        foreach (var display in Desktop.Displays())
            DockWindow.Add(menu, "Move to " + display.Key, async () =>
            {
                await Desktop.Place(app, Desktop.Fit(display.Work, .1, .1, .8, .8));
                Close();
            });
        dock.ShowDockMenu(menu, app.Title);
    }
}

public partial class DockWindow
{
    HashSet<string>? focusApps;
    internal void FocusApps(WindowLayout? layout)
    {
        focusApps = layout?.Slots.Select(s => s.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Latest != null) RenderApps(Latest);
    }
    internal PinOverlay.Layout CaptureGroups() => overlay.Capture();
    internal void ApplyGroups(PinOverlay.Layout layout)
    {
        overlay.RestoreGroups(layout);
        if (Latest != null) RenderApps(Latest);
    }
    WindowOverview? overview, hoverView;
    Tile? hoveringWindow;
    long sinceWindow, leaveWindow;
    internal Rect DockArea => CurrentWorkArea();
    internal void RestoreFiles(string name) => components?.OpenLayout(name);

    void OpenOverview(object sender, RoutedEventArgs e) => Overview();
    void NativeOverview(object sender, MouseButtonEventArgs e) { e.Handled = true; Send('\t'); }
    internal void Overview()
    {
        hoverView?.Close();
        if (overview != null) { overview.Close(); return; }
        overview = new(this, Desktop.Enumerate(), false);
        overview.Closed += (_, _) => overview = null;
        overview.Show();
        overview.Activate();
    }
    void CheckWindowHover()
    {
        if (!options.WindowPreviews && hoverView == null) return;
        long now = Environment.TickCount64;
        if (hoverView?.IsMouseOver == true) { leaveWindow = now; return; }
        var tile = options.WindowPreviews && Apps.IsMouseOver && !Shell.LeftDown && openMenus == 0 && dragging == null ?
            Apps.Children.OfType<Tile>().FirstOrDefault(t => t.IsMouseOver && t.Members.Length == 1 && t.Windows.Count > 0) : null;
        if (tile == null && hoverView != null && now - leaveWindow < 350) return;
        if (tile != hoveringWindow)
        {
            hoverView?.Close();
            hoveringWindow = tile;
            sinceWindow = now;
        }
        if (tile == null) return;
        leaveWindow = now;
        if (hoverView != null || now - sinceWindow < 600) return;
        var popup = hoverView = new WindowOverview(this, tile.Windows, true);
        var anchor = tile.PointToScreen(new Point(tile.ActualWidth / 2, 0));
        var dpi = VisualTreeHelper.GetDpi(this);
        var area = DockArea;
        popup.Left = Math.Clamp(anchor.X / dpi.DpiScaleX - popup.Width / 2, area.Left, area.Right - popup.Width);
        popup.Top = Math.Max(area.Top, anchor.Y / dpi.DpiScaleY - popup.Height - 6);
        popup.Closed += (_, _) => { hoverView = null; sinceWindow = Environment.TickCount64; };
        popup.Show();
    }
}
