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
        ZoomDesktop.Checked += (_, _) => Overlay.IsChecked = true;
        Overlay.Unchecked += (_, _) => ZoomDesktop.IsChecked = false;
        ThemePicker.ItemsSource = DockTheme.Themes.Keys;
        var monitors = new Dictionary<string, string> { [""] = "Primary display" };
        foreach (var d in Desktop.Displays()) monitors[d.Key] = $"{d.Key}   ·   {d.Screen.Right - d.Screen.Left} × {d.Screen.Bottom - d.Screen.Top}   ·   {d.Scale:P0}";
        if (!monitors.ContainsKey(value.Monitor)) monitors[value.Monitor] = value.Monitor + " · disconnected";
        DisplayPicker.ItemsSource = monitors;
        SearchShortcut.ItemsSource = new[] { "Ctrl+Alt+Space", "Ctrl+Shift+Space", "Off" };
        Populate(value);
        AccentInput.TextChanged += (_, _) => Preview();
        ZoomSlider.ValueChanged += (_, _) => Preview();
        MotionSlider.ValueChanged += (_, _) => Preview();
        SpacingSlider.ValueChanged += (_, _) => Preview();
        CustomIcons.Click += (_, _) => Preview();
        DisplayPicker.SelectionChanged += (_, _) => Preview();
        FollowAccent.Click += (_, _) => Preview();
        ThemePicker.SelectionChanged += (_, _) => Preview();
        GlassSlider.ValueChanged += (_, _) => Preview();
        Gap.ValueChanged += (_, _) => Preview();
        Reduction.ValueChanged += (_, _) => Preview();
        SizeSlider.ValueChanged += (_, _) => Preview();
        DelaySlider.ValueChanged += (_, _) => Preview();
        HoverGroups.Click += (_, _) => Preview();
        Stay.Click += (_, _) => Preview();
        Anchor.SelectionChanged += (_, _) => Preview();
    }
    void Populate(DockOptions v)
    {
        AccentInput.Text = v.Accent;
        SpacingSlider.Value = v.Spacing;
        ZoomSlider.Value = v.Zoom;
        MotionSlider.Value = v.Motion;
        CustomIcons.IsChecked = v.CustomIcons;
        SnapEdges.IsChecked = v.SnapEdges;
        HotCorner.IsChecked = v.HotCorner;
        SearchShortcut.SelectedItem = v.SearchShortcut;
        IndexFiles.IsChecked = v.IndexFiles;
        IndexContent.IsChecked = v.IndexContent;
        DisplayPicker.SelectedValue = v.Monitor;
        ThemePicker.SelectedItem = v.Theme;
        FollowAccent.IsChecked = v.FollowAccent;
        Stay.IsChecked = v.StayOnTop;
        SyncPins.IsChecked = v.SyncWindowsPins;
        HoverGroups.IsChecked = v.HoverGroups;
        WindowPreviews.IsChecked = v.WindowPreviews;
        SpringFolders.IsChecked = v.SpringFolders;
        DelaySlider.Value = v.SpringDelay;
        Overlay.IsChecked = v.DesktopOverlay;
        ZoomDesktop.IsChecked = v.DesktopOverlay && v.ZoomDesktop;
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
        (int)Gap.Value, (int)SizeSlider.Value, Suppress.IsChecked == true, (int)Reduction.Value, ThemePicker.SelectedItem as string ?? "Blue", FollowAccent.IsChecked == true, SyncPins.IsChecked == true, HoverGroups.IsChecked == true, Overlay.IsChecked == true, Sharing.IsChecked == true, (int)GlassSlider.Value, SpringFolders.IsChecked == true, (int)DelaySlider.Value, DisplayPicker.SelectedValue as string ?? "", SearchShortcut.SelectedItem as string ?? "Off", IndexFiles.IsChecked == true, WindowPreviews.IsChecked == true)
        {
            Spacing = (int)SpacingSlider.Value, Accent = Appearance.Colour(AccentInput.Text), Zoom = (int)ZoomSlider.Value,
            ZoomDesktop = Overlay.IsChecked == true && ZoomDesktop.IsChecked == true,
            IndexContent = IndexContent.IsChecked == true, Motion = (int)MotionSlider.Value, CustomIcons = CustomIcons.IsChecked == true, SnapEdges = SnapEdges.IsChecked == true, HotCorner = HotCorner.IsChecked == true
        };
    void Preview()
    {
        SpacingValue.Text = $"Icon spacing   {Values.Spacing:+0;-0;0} DIP";
        ZoomValue.Text = $"Hover magnification   {Values.Zoom}%";
        MotionValue.Text = $"Animation duration   {Values.Motion} ms";
        DelayValue.Text = $"{Values.SpringDelay} ms";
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
