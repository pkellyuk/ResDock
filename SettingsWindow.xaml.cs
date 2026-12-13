using System.Windows;
namespace ResDock;

public partial class SettingsWindow : Window
{
    readonly Action<DockOptions> preview;
    readonly Action<DockOptions> commit;
    internal bool Saved { get; private set; }
    internal SettingsWindow(DockOptions value, Action<DockOptions> preview, Action<DockOptions> commit)
    {
        this.preview = preview;
        this.commit = commit;
        MaxHeight = SystemParameters.WorkArea.Height - 20;
        InitializeComponent();
        ThemePicker.ItemsSource = DockTheme.Themes.Keys;
        Populate(value);
        FollowAccent.Click += (_, _) => Preview();
        ThemePicker.SelectionChanged += (_, _) => Preview();
        GlassSlider.ValueChanged += (_, _) => Preview();
        Gap.ValueChanged += (_, _) => Preview();
        Reduction.ValueChanged += (_, _) => Preview();
        SizeSlider.ValueChanged += (_, _) => Preview();
        HoverGroups.Click += (_, _) => Preview();
        Stay.Click += (_, _) => Preview();
        Anchor.SelectionChanged += (_, _) => Preview();
    }
    void Populate(DockOptions v)
    {
        ThemePicker.SelectedItem = v.Theme;
        FollowAccent.IsChecked = v.FollowAccent;
        Stay.IsChecked = v.StayOnTop;
        SyncPins.IsChecked = v.SyncWindowsPins;
        HoverGroups.IsChecked = v.HoverGroups;
        Overlay.IsChecked = v.DesktopOverlay;
        Sharing.IsChecked = v.LanSharing;
        Dodge.IsChecked = v.Dodge;
        Suppress.IsChecked = v.HideTaskbar;
        Anchor.SelectedIndex = v.ScreenEdge ? 1 : 0;
        GlassSlider.Value = v.GlassTransparency;
        Gap.Value = v.Gap;
        SizeSlider.Value = v.Height;
        Reduction.Value = v.StartReduction;
        Preview();
    }
    DockOptions Values => new(Dodge.IsChecked == true, Stay.IsChecked == true, Anchor.SelectedIndex == 1,
        (int)Gap.Value, (int)SizeSlider.Value, Suppress.IsChecked == true, (int)Reduction.Value, ThemePicker.SelectedItem as string ?? "Blue", FollowAccent.IsChecked == true, SyncPins.IsChecked == true, HoverGroups.IsChecked == true, Overlay.IsChecked == true, Sharing.IsChecked == true, (int)GlassSlider.Value);
    void Preview()
    {
        GlassOptions.Visibility = Values.Theme == "Glass" ? Visibility.Visible : Visibility.Collapsed;
        GlassValue.Text = $"{Values.GlassTransparency}%";
        FollowAccent.IsEnabled = Values.Theme == "Blue";
        GapValue.Text = $"{Values.Gap} DIP";
        HeightValue.Text = $"{Values.Height} DIP";
        ReductionValue.Text = $"{Values.StartReduction} DIP";
        ReductionHint.Text = $"Height with Start or Search open · {Values.StartHeight} DIP. Set reduction to zero to keep the usual height. Minimum height is 40 DIP.";
        preview(Values with { Dodge = false });
    }
    void Defaults(object sender, RoutedEventArgs e) => Populate(new());
    void Cancel(object sender, RoutedEventArgs e) => Close();
    void Save(object sender, RoutedEventArgs e)
    {
        try { commit(Values); Saved = true; Close(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { MessageBox.Show(this, ex.Message, "ResDock"); }
    }
}
