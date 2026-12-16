using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ResDock;

internal record DockOptions(bool Dodge = false, bool StayOnTop = true, bool ScreenEdge = false, int Gap = 12, int Height = 76, bool HideTaskbar = false, int StartReduction = 20, string Theme = "Blue", bool FollowAccent = false, bool SyncWindowsPins = true, bool HoverGroups = true, bool DesktopOverlay = false, bool LanSharing = false, int GlassTransparency = 22, bool SpringFolders = true, int SpringDelay = 700, string Monitor = "", string SearchShortcut = "Ctrl+Alt+Space", bool IndexFiles = false, bool WindowPreviews = false)
{
    public string Accent { get; init; } = "";
    public int Spacing { get; init; }
    public int Zoom { get; init; }
    public int Motion { get; init; } = 130;
    public bool IndexContent { get; init; }
    public bool CustomIcons { get; init; }
    public bool MiddleOverview { get; init; } = true;
    // Read the former single-corner preference once when loading older settings.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HotCorner { get; init; }
    public CornerAction TopLeft { get; init; }
    public CornerAction TopRight { get; init; }
    public CornerAction BottomLeft { get; init; }
    public CornerAction BottomRight { get; init; }
    internal bool HasCorners => TopLeft != 0 || TopRight != 0 || BottomLeft != 0 || BottomRight != 0;
    public bool SnapEdges { get; init; }
    public int EdgePanPercent { get; init; } = 130;
    public bool DesktopGrid { get; init; }
    public bool ZoomDesktop { get; init; }
    public int Schema => Maintenance.Schema;
    public DockOptions Validated() => this with
    {
        HotCorner = false,
        TopLeft = HotCorner ? CornerAction.Overview : ValidCorner(TopLeft),
        TopRight = ValidCorner(TopRight),
        BottomLeft = ValidCorner(BottomLeft),
        BottomRight = ValidCorner(BottomRight),
        Accent = Appearance.Colour(Accent),
        ZoomDesktop = DesktopOverlay && ZoomDesktop,
        Spacing = Math.Clamp(Spacing, -4, 16),
        Zoom = Math.Clamp(Zoom, 0, 30),
        EdgePanPercent = Math.Clamp(EdgePanPercent, 0, 300),
        Motion = Math.Clamp(Motion, 0, 400),
        Monitor = Monitor ?? "",
        SearchShortcut = SearchShortcut is "Ctrl+Shift+Space" or "Off" ? SearchShortcut : "Ctrl+Alt+Space",
        SpringDelay = Math.Clamp(SpringDelay, 300, 1800),
        GlassTransparency = Math.Clamp(GlassTransparency, 0, 95),
        Gap = Math.Clamp(Gap, 0, 32),
        Height = Math.Clamp(Height, 52, 108),
        StartReduction = Math.Clamp(StartReduction, 0, 68),
        Theme = Theme != null && DockTheme.Themes.ContainsKey(Theme) ? Theme : "Blue"
    };
    static CornerAction ValidCorner(CornerAction action) => Enum.IsDefined(action) ? action : CornerAction.Off;
    internal int StartHeight => Math.Max(40, Height - StartReduction);
}

internal sealed class Preferences(string? path = null)
{
    readonly string file = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResDock", "settings.json");
    public DockOptions Load()
    {
        try { return JsonSerializer.Deserialize<DockOptions>(File.ReadAllText(file))?.Validated() ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(DockOptions options)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(options.Validated(), new JsonSerializerOptions { WriteIndented = true }));
        if (File.Exists(file)) File.Replace(file + ".tmp", file, file + ".previous");
        else File.Move(file + ".tmp", file);
    }
}

static partial class Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct Cursor { public int X, Y; }
    [DllImport("user32")] static extern bool GetCursorPos(out Cursor p);
    [DllImport("user32")] static extern bool GetWindowRect(nint h, out Bounds rect);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(nint h, StringBuilder name, int size);
    [DllImport("dwmapi", EntryPoint = "DwmGetWindowAttribute")] static extern int Frame(nint h, int attr, out Bounds rect, int size);

    // Immersive shell panels are not always returned by EnumWindows. Track
    // the foreground HWND and measure in device pixels, including keyboard Start.
    static nint lastPanelCandidate;
    static uint lastOwner;
    static bool shellPanel;
    internal static Rect? Panel()
    {
        var h = GetForegroundWindow();
        if (h == 0) return null;
        GetWindowThreadProcessId(h, out var pid);
        if (lastPanelCandidate != h || lastOwner != pid)
        {
            lastPanelCandidate = h;
            lastOwner = pid;
            shellPanel = Path.GetFileName(Executable(pid)) is "StartMenuExperienceHost.exe" or "SearchHost.exe";
        }
        if (!shellPanel || !Shell.IsWindowVisible(h) || IsIconic(h) ||
            (DwmGetWindowAttribute(h, 14, out var cloak, 4) == 0 && cloak != 0)) return null;
        if (Frame(h, 9, out var r, 16) != 0 && !GetWindowRect(h, out r)) return null;
        if (r.Right <= r.Left || r.Bottom <= r.Top) return null;
        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    internal static void DismissStart()
    {
        // The overlay refuses activation, so Start never gets the usual focus loss.
        if (Panel() != null) Shell.DismissPanel(lastPanelCandidate);
    }

    internal static Point Pointer() => GetCursorPos(out var p) ? new(p.X, p.Y) : new(-1, -1);

    internal static bool Obstructs(nint h, Rect footprint)
    {
        if (!Shell.IsWindowVisible(h) || IsIconic(h)) return false;
        GetWindowThreadProcessId(h, out var pid);
        if (pid == Environment.ProcessId) return false;
        int style = GetWindowLongW(h, -20);
        if ((style & 0x08000000) != 0 || (style & 0x80020) == 0x80020) return false;
        if (Frame(h, 9, out var r, 16) != 0 && !GetWindowRect(h, out r)) return false;
        if (r.Right <= r.Left || r.Bottom <= r.Top || r.Right <= footprint.Left || r.Left >= footprint.Right ||
            r.Bottom <= footprint.Top || r.Top >= footprint.Bottom) return false;
        if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return false;
        var name = new StringBuilder(128);
        GetClassName(h, name, name.Capacity);
        return name.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "tooltips_class32" or "#32768" or "SysShadow" or "TopLevelWindowForOverflowXamlIsland");
    }

    internal static bool Overlap(Rect footprint)
    {
        bool blocked = false;
        EnumWindows((h, _) =>
        {
            blocked = Obstructs(h, footprint);
            return !blocked;
        }, 0);
        return blocked;
    }
}

// Two consistent samples before hiding or revealing. Test the normal footprint
// even when transparent so visibility never feeds back into overlap detection.
internal sealed class DodgeState
{
    long? edgeSince, blockedSince, clearSince;
    long holdUntil;
    public bool Hidden { get; private set; }
    public bool Revealing { get; private set; }

    public void Update(long now, bool blocked, bool atEdge, bool hovering, bool interacting)
    {
        if (atEdge) edgeSince ??= now;
        else edgeSince = null;
        if (blocked) { blockedSince ??= now; clearSince = null; }
        else { clearSince ??= now; blockedSince = null; }
        if (interacting || now - edgeSince >= 100 || (!Hidden && hovering))
        {
            holdUntil = now + 450;
            Hidden = false;
            Revealing = blocked;
        }
        else if (now >= holdUntil)
        {
            Revealing = false;
            if (now - blockedSince >= 160) Hidden = true;
            if (now - clearSince >= 100) Hidden = false;
        }
    }
}

public partial class DockWindow
{
    readonly DispatcherTimer dodgeTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    readonly Preferences preferences;
    DockOptions options = new();
    DodgeState dodge = new();
    SettingsWindow? settings;
    int openMenus, openGroups;
    bool KeepDockAbove => openGroups > 0 || options.StayOnTop || (options.Dodge && dodge.Revealing);
    internal Rect Footprint => new(Surface.PointToScreen(new Point(0, 0)), Surface.PointToScreen(new Point(Surface.ActualWidth, Surface.ActualHeight)));

    void RefreshTheme()
    {
        ApplyTheme(options);
        components?.Preview(options);
    }

    internal static void ApplyTheme(DockOptions options)
    {
        var resources = Application.Current.Resources;
        var palette = SystemParameters.HighContrast ? DockTheme.Contrast() : DockTheme.Themes[options.Theme];
        if (!SystemParameters.HighContrast && options.Theme == "Blue" && options.FollowAccent)
            palette = palette.Tinted(DockTheme.WindowsAccent());
        int transparency = !SystemParameters.HighContrast && options.Theme == "Glass" ? options.GlassTransparency : 0;
        string accent = SystemParameters.HighContrast ? "" : options.Accent;
        if (Equals(resources["CurrentDockTheme"], palette) && Equals(resources["GlassTransparency"], transparency) &&
            Equals(resources["CustomAccent"], accent)) return;
        palette.Apply(resources, transparency);
        resources["CustomAccent"] = accent;
        if (accent != "")
        {
            var color = (Color)ColorConverter.ConvertFromString(accent);
            resources["DockAccent"] = new SolidColorBrush(color);
            color.A = 66;
            resources["DockSelected"] = new SolidColorBrush(color);
        }
        resources["GlassTransparency"] = transparency;
        resources["CurrentDockTheme"] = palette;
    }

    internal void Configure(DockOptions value)
    {
        options = value.Validated();
        UpdateDisplay();
        RefreshTheme();
        foreach (var tile in tiles.Values) tile.StyleTile(options);
        dodge = new();
        Topmost = KeepDockAbove;
        Opacity = 1;
        Position();
        dodgeTimer.Start();
    }

    double? panelBottom;
    long lastPanel;
    internal void UpdatePanel()
    {
        if (!IsLoaded) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
        var panel = Desktop.Panel();
        double? bottom = null;
        var screen = DockScreen();
        if (panel is Rect bounds && bounds.Left < screen.Right * dpi && bounds.Right > screen.Left * dpi &&
            bounds.Top < screen.Bottom * dpi && bounds.Bottom > screen.Top * dpi)
        {
            bottom = bounds.Bottom / dpi;
            lastPanel = Environment.TickCount64;
        }
        else if (panelBottom != null && Environment.TickCount64 - lastPanel < 180) return;
        SetPanelBottom(bottom);
    }

    internal void SetPanelBottom(double? bottom)
    {
        if (bottom == panelBottom) return;
        panelBottom = bottom;
        Position();
    }

    Desktop.Display? chosen;
    void UpdateDisplay() => chosen = string.IsNullOrEmpty(options.Monitor) ? null :
        Desktop.Displays().FirstOrDefault(d => d.Key == options.Monitor);

    Rect DockScreen()
    {
        if (chosen == null) return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        var r = chosen.Screen;
        double scale = chosen.Scale;
        return new Rect(r.Left / scale, r.Top / scale, (r.Right - r.Left) / scale, (r.Bottom - r.Top) / scale);
    }

    Rect CurrentWorkArea()
    {
        if (chosen != null) return chosen.Bounds;
        // WPF can cache the old work area across a nonpersistent change.
        if (dockHandle != 0 && Desktop.Area(Desktop.MonitorOf(Shell.FindWindow("Shell_TrayWnd"))) is { } area)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var r = area.Work;
            return new Rect(r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY,
                (r.Right - r.Left) / dpi.DpiScaleX, (r.Bottom - r.Top) / dpi.DpiScaleY);
        }
        return SystemParameters.WorkArea;
    }

    void Position()
    {
        var area = options.ScreenEdge ? DockScreen() : CurrentWorkArea();
        // Keep the native window and scroll viewport at their normal size.
        // Only scale the visible surface, around its bottom center.
        double anchor = area.Bottom - options.Gap;
        double scale = Math.Min(options.Height / 76d, Math.Max(0.1, (area.Width - 32) / 498));
        double ratio = 1;
        if (panelBottom is double bottom)
        {
            ratio = (double)options.StartHeight / options.Height;
            // Use available gap for clearance without leaving the chosen area.
            // Never move sideways or shrink further to chase the panel bounds.
            anchor = Math.Clamp(bottom + 5 + 76 * scale * ratio, anchor, area.Bottom);
        }
        if (PanelScale.RenderTransform is not ScaleTransform visual || visual.ScaleX != ratio)
            PanelScale.RenderTransform = new ScaleTransform(ratio, ratio);
        if (Surface.LayoutTransform is not ScaleTransform current || current.ScaleX != scale)
            Surface.LayoutTransform = new ScaleTransform(scale, scale);
        Strip.MaxWidth = Math.Max(56, (area.Width - 32) / scale - 426);
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = anchor - ActualHeight + PanelScale.Margin.Bottom;
    }

    bool fullscreen, highContrast;
    internal void CheckDodge()
    {
        if (!IsLoaded) return;
        var foreground = Desktop.GetForegroundWindow();
        bool cover = openMenus == 0 && openGroups == 0 && settings == null && !IsMouseCaptureWithin &&
            foreground != 0 && Desktop.MonitorOf(foreground) == Desktop.MonitorOf(dockHandle) &&
            Desktop.CoversScreen(foreground);
        if (cover != fullscreen)
        {
            fullscreen = cover;
            Opacity = cover || (options.Dodge && dodge.Hidden) ? 0 : 1;
        }
        CheckCorners();
        if (cover) return;
        CheckGestures();
        UpdatePanel();
        CheckGroupHover();
        CheckWindowHover();
        if (!options.Dodge) return;
        var rect = Footprint;
        var pointer = Desktop.Pointer();
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
        double bottom = (options.ScreenEdge ? DockScreen().Bottom : CurrentWorkArea().Bottom) * dpi;
        bool aligned = pointer.X >= rect.Left && pointer.X < rect.Right;
        double screen = DockScreen().Bottom * dpi;
        bool edge = aligned && ((pointer.Y >= bottom - 6 * dpi && pointer.Y < bottom) ||
            (pointer.Y >= screen - 5 * dpi && pointer.Y < screen));
        bool near = aligned && pointer.Y >= rect.Top && pointer.Y < (dodge.Revealing ? screen : bottom);
        ApplyDodge(Environment.TickCount64, Desktop.Overlap(rect), edge, near);
    }

    internal void ApplyDodge(long now, bool blocked, bool edge, bool near)
    {
        bool busy = panelBottom != null || openMenus > 0 || settings != null || dropNotice.IsOpen || trayBusy || IsMouseCaptureWithin;
        dodge.Update(now, blocked, edge, near, busy);
        if (Topmost != KeepDockAbove) Topmost = KeepDockAbove;
        // A fully transparent layered WPF window passes pointer input to the app below.
        Opacity = dodge.Hidden ? 0 : 1;
    }

    TaskbarGuard? guard;
    internal void SetSuppression(bool enabled)
    {
        if (enabled) guard ??= new TaskbarGuard();
        else { guard?.Dispose(); guard = null; }
    }
    void Commit(DockOptions value)
    {
        bool previous = guard != null;
        SetSuppression(value.HideTaskbar);
        try
        {
            SetExtras(value);
            preferences.Save(value);
        }
        catch { SetSuppression(previous); SetExtras(preferences.Load()); throw; }
        Configure(value);
        SetPinSync(value.SyncWindowsPins);
    }

    internal void ShowSettings()
    {
        if (settings != null) { settings.Activate(); return; }
        var original = options;
        settings = new SettingsWindow(original, Configure, Commit, Maintenance.Root);
        settings.Closed += (_, _) =>
        {
            if (!settings.Saved) Configure(original);
            settings = null;
        };
        settings.Show();
        settings.Topmost = true;
        settings.Activate();
        settings.Topmost = false;
    }

    internal void ShowMenu(ContextMenu menu)
    {
        menu.StaysOpen = false;
        void Opened(object sender, RoutedEventArgs args)
        {
            menu.Opened -= Opened;
            MenuSession.Attach(menu);
        }
        void End(object sender, RoutedEventArgs args)
        {
            menu.Opened -= Opened;
            menu.Closed -= End;
            openMenus--;
        }
        menu.Opened += Opened;
        menu.Closed += End;
        openMenus++;
        menu.IsOpen = true;
    }
}
