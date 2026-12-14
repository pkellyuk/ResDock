using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using static ResDock.WindowThumbnails;

namespace ResDock;

internal static class WindowThumbnails
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Properties
    {
        public uint Flags;
        public Desktop.PixelRect Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }
    [DllImport("dwmapi")] internal static extern int DwmRegisterThumbnail(nint target, nint source, out nint thumbnail);
    [DllImport("dwmapi")] internal static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("dwmapi")] internal static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref Properties properties);
    [DllImport("dwmapi")] internal static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out long size);
}

internal partial class WindowOverview : Window
{
    readonly DockWindow dock;
    readonly AppWindow[] windows;
    readonly bool compact;
    readonly List<(AppWindow App, Border Box, Grid Preview, nint Handle, double Aspect)> cards = [];
    int selected;
    bool ready;
    internal WindowOverview(DockWindow dock, IEnumerable<AppWindow> windows, bool compact)
    {
        InitializeComponent();
        this.dock = dock;
        this.compact = compact;
        this.windows = windows.OrderBy(w => Pins.Label(w.Path)).ToArray();
        var area = dock.DockArea;
        Width = Math.Min(area.Width, compact ? Math.Min(4, Math.Max(1, this.windows.Length)) * 245 + 58 : Math.Min(1320, area.Width * .91));
        Height = Math.Min(area.Height, compact ? 212 : Math.Min(860, area.Height * .86));
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
        if (compact)
        {
            Header.Visibility = Foot.Visibility = Visibility.Collapsed;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
        }
        Loaded += (_, _) => { ready = true; Draw(); if (!compact) Filter.Focus(); };
        SizeChanged += (_, _) => UpdateImages();
        Closed += (_, _) => { ready = false; Release(); };
    }

    void Search(object sender, TextChangedEventArgs args) { if (ready) Draw(); }
    void Release()
    {
        foreach (var card in cards) if (card.Handle != 0) DwmUnregisterThumbnail(card.Handle);
        cards.Clear();
        Cards.Children.Clear();
    }

    void Draw()
    {
        Release();
        var target = new WindowInteropHelper(this).Handle;
        Hint.Visibility = Filter.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var app in windows.Where(w => (w.Title + " " + Pins.Label(w.Path)).Contains(Filter.Text, StringComparison.OrdinalIgnoreCase)))
        {
            var preview = new Grid { Height = compact ? 119 : 146 };
            preview.Children.Add(new Image { Source = Desktop.Icon(app.Path), Width = 40, Height = 40 });
            var title = new TextBlock { Text = app.Title, Margin = new(3,6,3,0), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
            var content = new StackPanel { Children = { preview, title } };
            if (!compact)
            {
                var appName = new TextBlock { Text = Pins.Label(app.Path), Margin = new(3,2,3,2), TextTrimming = TextTrimming.CharacterEllipsis };
                appName.SetResourceReference(ForegroundProperty, "DockMuted");
                content.Children.Add(appName);
            }
            var border = new Border { Child = content, Margin = new(5), Padding = new(7), CornerRadius = new(10), BorderThickness = new(2),
                Width = compact ? 232 : 286, Cursor = Cursors.Hand, ToolTip = app.Title };
            border.SetResourceReference(BackgroundProperty, "DockTrack");
            System.Windows.Automation.AutomationProperties.SetName(border, app.Title);
            int index = cards.Count;
            border.MouseEnter += (_, _) => Select(index);
            border.MouseLeftButtonUp += (_, _) => ActivateApp(app);
            border.MouseRightButtonUp += (_, _) => SnapMenu(border, app);
            Cards.Children.Add(border);
            nint thumbnail = 0;
            double ratio = 1;
            if (Desktop.StillOwned(app) && DwmRegisterThumbnail(target, app.Handle, out thumbnail) == 0 &&
                DwmQueryThumbnailSourceSize(thumbnail, out var size) == 0 && size > 0)
                ratio = Math.Max(.01, (uint)size / (double)Math.Max(1, size >> 32));
            cards.Add((app, border, preview, thumbnail, ratio));
        }
        Select(0);
        Dispatcher.InvokeAsync(UpdateImages, System.Windows.Threading.DispatcherPriority.Loaded);
    }
    void Select(int index)
    {
        if (cards.Count == 0) return;
        selected = (index + cards.Count * 100) % cards.Count;
        for (int i = 0; i < cards.Count; i++)
            cards[i].Box.SetResourceReference(Border.BorderBrushProperty, selected == i ? "DockAccent" : "DockTrack");
    }
    void Scrolled(object sender, ScrollChangedEventArgs e) => UpdateImages();
    void UpdateImages()
    {
        if (!ready) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        foreach (var card in cards.Where(c => c.Handle != 0))
        {
            var p = card.Preview.TranslatePoint(new(), this);
            var y = card.Preview.TranslatePoint(new(), Viewport).Y;
            var width = Math.Min(card.Preview.ActualWidth, card.Preview.ActualHeight * card.Aspect);
            var height = width / card.Aspect;
            double x0 = p.X + (card.Preview.ActualWidth - width) / 2, y0 = p.Y + (card.Preview.ActualHeight - height) / 2;
            var props = new Properties
            {
                Flags = 1 | 4 | 8, Opacity = 255,
                Visible = y >= 0 && y + card.Preview.ActualHeight <= Viewport.ActualHeight && width > 0 ? 1 : 0,
                Destination = new((int)(x0 * dpi.DpiScaleX), (int)(y0 * dpi.DpiScaleY),
                    (int)((x0 + width) * dpi.DpiScaleX), (int)((y0 + height) * dpi.DpiScaleY))
            };
            DwmUpdateThumbnailProperties(card.Handle, ref props);
        }
    }

    void ActivateApp(AppWindow app) { Close(); Desktop.Activate(app, false); }
    void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Enter && cards.Count != 0) ActivateApp(cards[selected].App);
        else if (e.Key is Key.Right or Key.Left or Key.Down or Key.Up && cards.Count > 0)
        {
            int cols = Math.Max(1, (int)(Cards.ActualWidth / (compact ? 242 : 296)));
            Select(selected + (e.Key switch { Key.Left => -1, Key.Right => 1, Key.Down => cols, _ => -cols }));
            cards[selected].Box.BringIntoView();
        }
        else return;
        e.Handled = true;
    }
    void Dismiss(object sender, RoutedEventArgs e) => Close();
}
