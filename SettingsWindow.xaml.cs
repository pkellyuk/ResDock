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
        Populate(value);
        Gap.ValueChanged += (_, _) => Preview();
        SizeSlider.ValueChanged += (_, _) => Preview();
        Stay.Click += (_, _) => Preview();
        Anchor.SelectionChanged += (_, _) => Preview();
    }
    void Populate(DockOptions v)
    {
        Stay.IsChecked = v.StayOnTop;
        Dodge.IsChecked = v.Dodge;
        Suppress.IsChecked = v.HideTaskbar;
        Anchor.SelectedIndex = v.ScreenEdge ? 1 : 0;
        Gap.Value = v.Gap;
        SizeSlider.Value = v.Height;
        Preview();
    }
    DockOptions Values => new(Dodge.IsChecked == true, Stay.IsChecked == true, Anchor.SelectedIndex == 1,
        (int)Gap.Value, (int)SizeSlider.Value, Suppress.IsChecked == true);
    void Preview()
    {
        GapValue.Text = $"{Values.Gap} DIP";
        HeightValue.Text = $"{Values.Height} DIP";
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
