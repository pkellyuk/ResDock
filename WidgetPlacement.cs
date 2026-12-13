using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ResDock;

public partial class DockWindow
{
    Window? widgets;
    void ShowWidgets()
    {
        if (widgets != null) { widgets.Close(); return; }
        var popup = widgets = new Window { Title = "ResDock · Widgets", SizeToContent = SizeToContent.WidthAndHeight,
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, MaxHeight = DockArea.Height };
        var card = new WidgetBoard(() => components?.DeviceStatus ?? "Sharing off",
            components is { Enabled.DesktopOverlay: true } or { Enabled.LanSharing: true } ? components.Transfers : null, popup.Close);
        card.Grip.DragDelta += (_, e) => { popup.Left += e.HorizontalChange; popup.Top += e.VerticalChange; };
        popup.Content = new ScrollViewer { Content = card, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        popup.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) popup.Close(); };
        popup.Closed += (_, _) => widgets = null;
        popup.Show();
    }
}
internal sealed partial class Components
{
    internal string DeviceStatus => !Enabled.LanSharing ? "Sharing off" : $"{devices.Length} paired   ·   {(copying == Guid.Empty ? "No active transfer" : "Transferring")}";
}

internal partial class ThisPcIcon
{
    internal WidgetBoard? Widgets { get; private set; }
    string WidgetFile => Path.ChangeExtension(file, ".widget");
    void LoadWidgets()
    {
        try
        {
            if (File.Exists(WidgetFile)) ToggleWidgets(Point.Parse(File.ReadAllText(WidgetFile)));
        }
        catch (Exception ex) when (ex is IOException or FormatException or InvalidOperationException or UnauthorizedAccessException) { }
    }
    internal void ToggleWidgets(Point position)
    {
        if (Widgets != null)
        {
            Board.Children.Remove(Widgets);
            Widgets = null;
            Run(() => File.Delete(WidgetFile));
            return;
        }
        var board = Widgets = new WidgetBoard(() => $"{dock.Peers.Count()} paired   ·   {string.Join(", ", dock.Peers.Select(p => p.Name))}",
            dock.ShowTransfers, () => ToggleWidgets(default));
        Board.Children.Add(board);
        void Place(Point p)
        {
            Canvas.SetLeft(board, Math.Clamp(p.X, 0, Math.Max(0, Width - board.Width)));
            Canvas.SetTop(board, Math.Clamp(p.Y, 0, Math.Max(0, Height - board.ActualHeight)));
        }
        void Remember() => Run(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(WidgetFile, new Point(Canvas.GetLeft(board), Canvas.GetTop(board)).ToString(System.Globalization.CultureInfo.InvariantCulture));
        });
        Place(position);
        board.SizeChanged += (_, _) => Place(new(Canvas.GetLeft(board), Canvas.GetTop(board)));
        board.Grip.DragDelta += (_, e) => Place(new(Canvas.GetLeft(board) + e.HorizontalChange, Canvas.GetTop(board) + e.VerticalChange));
        board.Grip.DragCompleted += (_, _) => Remember();
        Remember();
    }
}
