using System.Windows;
using System.Windows.Media;

namespace ResDock;

internal sealed record DockTheme(string Top, string Bottom, string Rim, string Text, string Muted,
    string Accent, string Cpu, string Memory, string Track, string Hover, string Selected, string Popup, string Badge)
{
    internal static readonly Dictionary<string, DockTheme> Themes = new()
    {
        ["Blue"] = new("#F2343E52", "#F6191F2D", "#68C4D2E9", "#F1F5FF", "#C0CBDF",
            "#65CAFF", "#48DEF0", "#D4A0FF", "#36FFFFFF", "#32FFFFFF", "#289BCDFF", "#FB1D2331", "#356ABE"),
        ["Dark"] = new("#FF252629", "#FF101113", "#605B6069", "#F7F8FA", "#C3C4CD",
            "#8AC8FF", "#49E3D4", "#C6A0FF", "#3BFFFFFF", "#30FFFFFF", "#404D98D5", "#FF1C1D21", "#425EB2"),
        ["Light"] = new("#FBFFFFFF", "#F8DFE8F3", "#95758CA9", "#12253E", "#405777",
            "#0368B9", "#006E81", "#7B31BA", "#39243F62", "#20235892", "#302677D3", "#FFF5F8FF", "#1959A8"),
        ["Glass"] = new("#C0344658", "#D40D1A30", "#B3E6F8FF", "#FFFFFF", "#E0F0FF",
            "#8CE7FF", "#60F8E6", "#E6BAFF", "#50FFFFFF", "#3AFFFFFF", "#417DE5FF", "#F31B2A3E", "#305A95")
    };

    internal static DockTheme Contrast()
    {
        var paper = SystemColors.WindowColor.ToString();
        var ink = SystemColors.WindowTextColor.ToString();
        var edge = SystemColors.HotTrackColor.ToString();
        var hover = SystemColors.HighlightColor;
        hover.A = 92;
        return new(paper, paper, ink, ink, ink, ink, edge, ink, hover.ToString(), hover.ToString(), hover.ToString(), paper, edge);
    }

    internal static Color WindowsAccent()
    {
        try
        {
            // Windows stores the current user's DWM accent in ABGR byte order.
            if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM",
                "AccentColor", null) is int value)
                return Color.FromRgb((byte)value, (byte)(value >> 8), (byte)(value >> 16));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return SystemParameters.WindowGlassColor;
    }

    internal DockTheme Tinted(Color accent)
    {
        // Keep the surface dark and foreground bright, even for extreme accents.
        string Mix(string baseColor, double amount)
        {
            var c = Parse(baseColor);
            byte Blend(byte a, byte b) => (byte)Math.Round(a * (1 - amount) + b * amount);
            return Color.FromArgb(c.A, Blend(c.R, accent.R), Blend(c.G, accent.G), Blend(c.B, accent.B)).ToString();
        }
        return this with
        {
            Top = Mix(Top, .26),
            Bottom = Mix(Bottom, .13),
            Rim = Mix(Rim, .36),
            Accent = Mix("#FFFFFF", .52),
            Selected = Mix("#60FFFFFF", .75),
            Badge = Mix("#101826", .52)
        };
    }

    static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);
    internal void Apply(ResourceDictionary resources, int transparency = 22)
    {
        var surface = new LinearGradientBrush(Parse(Top), Parse(Bottom), new Point(.25, 0), new Point(.35, 1));
        if (this == Themes["Glass"])
        {
            // Translucent tinted surface with a soft highlight. No screen capture.
            surface.StartPoint = new Point(.45, 0);
            surface.EndPoint = new Point(.47, 1);
            surface.GradientStops.Add(new GradientStop(Parse("#C15B7080"), .035));
            surface.GradientStops.Add(new GradientStop(Parse("#B91B344B"), .48));
            foreach (var stop in surface.GradientStops)
            {
                var color = stop.Color;
                color.A = (byte)Math.Clamp(Math.Round(color.A * (100 - transparency) / 78d), 0, 255);
                if (transparency == 0) color.A = 255;
                stop.Color = color;
            }
        }
        surface.Freeze();
        resources["DockSurface"] = surface;
        // Layer the Files background once. Keep the foreground and controls opaque.
        if (this == Themes["Glass"]) resources["FileSurface"] = surface;
        else
        {
            var color = Parse(Popup);
            color.A = 255;
            var background = new SolidColorBrush(color);
            background.Freeze();
            resources["FileSurface"] = background;
        }
        void Set(string key, string value)
        {
            var brush = new SolidColorBrush(Parse(value));
            brush.Freeze();
            resources[key] = brush;
        }
        Set("DockRim", Rim);
        Set("DockText", Text);
        Set("DockMuted", Muted);
        Set("DockAccent", Accent);
        Set("DockCpu", Cpu);
        Set("DockMemory", Memory);
        Set("DockTrack", Track);
        Set("DockHover", Hover);
        Set("DockSelected", Selected);
        Set("DockPopup", Popup);
        Set("DockBadge", Badge);
    }
}
