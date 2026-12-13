using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ResDock;

// Only this data-only subset of preferences can leave the PC in a theme.
internal sealed record Appearance(string Theme, int Transparency, int Height, int Gap, string Accent,
    int Spacing, int Zoom, int Motion, bool CustomIcons)
{
    internal static Appearance From(DockOptions options) => new(options.Theme, options.GlassTransparency, options.Height,
        options.Gap, options.Accent, options.Spacing, options.Zoom, options.Motion, options.CustomIcons);
    internal DockOptions Apply(DockOptions basis) => (basis with
    {
        Theme = Theme, GlassTransparency = Transparency, Height = Height, Gap = Gap, Accent = Accent,
        Spacing = Spacing, Zoom = Zoom, Motion = Motion, CustomIcons = CustomIcons, FollowAccent = false
    }).Validated();
    internal static Appearance Load(string path)
    {
        using var source = File.OpenRead(path);
        if (source.Length > 16384) throw new IOException("Theme is too large.");
        var theme = JsonSerializer.Deserialize<Appearance>(source, new JsonSerializerOptions
        {
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        });
        if (theme?.Theme == null || !DockTheme.Themes.ContainsKey(theme.Theme) || theme.Accent == null ||
            Colour(theme.Accent) != theme.Accent || From(theme.Apply(new DockOptions())) != theme)
            throw new IOException("Invalid theme.");
        return theme;
    }
    internal static string Colour(string? value) => value is { Length: 7 } && Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$") ? value : "";
}

public partial class SettingsWindow
{
    void SaveProfile(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "ResDock theme|*.resdock-theme", FileName = "My theme.resdock-theme" };
        if (picker.ShowDialog(this) != true) return;
        try { File.WriteAllText(picker.FileName, JsonSerializer.Serialize(Appearance.From(Values), new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Export theme"); }
    }
    void ReadProfile(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "ResDock theme|*.resdock-theme" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            Populate(Appearance.Load(picker.FileName).Apply(Values));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Import theme"); }
    }
}

partial class Tile
{
    ImageSource? initial;
    bool custom;
    internal void StyleTile(DockOptions value)
    {
        Width = 56 + value.Spacing;
        if (custom == value.CustomIcons || artwork == null) return;
        custom = value.CustomIcons;
        initial ??= artwork.Source;
        artwork.Source = initial;
        if (!custom) return;
        try
        {
            var path = Path.Combine(Maintenance.Root, "icons", Path.GetFileNameWithoutExtension(ItemPath) + ".png");
            if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024) return;
            using var file = File.OpenRead(FileHost.Local(path));
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = file;
            image.DecodePixelWidth = 72;
            image.EndInit();
            image.Freeze();
            artwork.Source = image;
        }
        catch (Exception) { artwork.Source = initial; }
    }
    internal void Magnify(DockOptions options, bool enter)
    {
        if (artwork == null) return;
        if (artwork.RenderTransform is not ScaleTransform transform || transform.IsFrozen)
        {
            if (options.Zoom == 0) return;
            artwork.RenderTransformOrigin = new Point(.5, .8);
            artwork.RenderTransform = transform = new ScaleTransform();
        }
        double factor = enter ? 1 + options.Zoom / 100d : 1;
        int duration = SystemParameters.ClientAreaAnimation ? options.Motion : 0;
        var animation = new DoubleAnimation(factor, TimeSpan.FromMilliseconds(duration));
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }
}
