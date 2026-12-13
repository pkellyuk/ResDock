using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace ResDock;

internal sealed class Pins
{
    readonly string file;
    bool unreadable;
    internal string LayoutFile => Path.Combine(Path.GetDirectoryName(file)!, "windows-pins.json");

    public Pins(string? storagePath = null) => file = storagePath ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResDock", "pins.txt");

    public static bool IsApp(string path) => Desktop.IsPackage(path) || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    internal static bool CanMeasure(string path) => IsApp(path) || path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    public static string Label(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var label = extension is ".exe" or ".lnk" or ".url" ?
            Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
        return string.IsNullOrWhiteSpace(label) ? path : label;
    }

    // Keep the original path, including the .lnk itself. Two shortcuts to the same
    // program may supply entirely different arguments and working directories.
    static string? Normalize(string? path)
    {
        if (path != null && Desktop.IsPackage(path)) return path;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return null; }
    }

    public List<string> Load()
    {
        try
        {
            return File.ReadAllLines(file).Select(Normalize).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            unreadable = true;
            MessageBox.Show(e.Message, "ResDock");
        }
        return new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Microsoft","Edge","Application","msedge.exe")
        }.Where(File.Exists).ToList();
    }

    public void Save(List<string> pins)
    {
        if (unreadable) throw new IOException("Could not read the pin list. Check permissions and restart ResDock.");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllLines(file + ".tmp", pins);
        File.Move(file + ".tmp", file, true);
    }

    internal static DragDropEffects Effect(IDataObject data, DragDropEffects allowed)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop))
                return allowed.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : allowed & DragDropEffects.Copy;
        }
        catch (COMException) { }
        return DragDropEffects.None;
    }

    internal record Batch(List<string> Added, int Duplicates, int Skipped)
    {
        public string Message => $"{Added.Count} pinned" +
            (Duplicates > 0 ? $"   ·   {Duplicates} already pinned" : "") +
            (Skipped > 0 ? $"   ·   {Skipped} unavailable" : "");
    }

    internal static Batch ReadDrop(IDataObject data, IEnumerable<string> current)
    {
        var known = current.ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> added = [];
        int duplicates = 0, skipped = 0;
        if (data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
            return new(added, 0, 1);
        foreach (var raw in paths)
        {
            var path = Normalize(raw);
            if (path == null || (!File.Exists(path) && !Directory.Exists(path))) skipped++;
            else if (!known.Add(path)) duplicates++;
            else added.Add(path);
        }
        return new(added, duplicates, skipped);
    }
}

public partial class DockWindow
{
    readonly TextBlock notice = new() { Foreground = Brushes.White, FontSize = 13 };
    readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromSeconds(2.5) };
    Popup dropNotice = null!;

    void EnablePinDrops()
    {
        dropNotice = new Popup
        {
            PlacementTarget = Surface,
            Placement = PlacementMode.Top,
            VerticalOffset = -6,
            AllowsTransparency = true,
            IsHitTestVisible = false,
            StaysOpen = true,
            Child = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(31, 41, 59)),
                CornerRadius = new(10),
                Padding = new(14, 8, 14, 8),
                Child = notice
            }
        };
        notice.SetResourceReference(TextBlock.ForegroundProperty, "DockText");
        ((Border)dropNotice.Child).SetResourceReference(Border.BackgroundProperty, "DockPopup");
        dismiss.Tick += (_, _) => HideNotice();
        pinTimer.Tick += CheckPinHover;
        Closed += (_, _) => { EndPinHover(); HideNotice(); };
        AllowDrop = true;
        PreviewDragEnter += DragFeedback;
        PreviewDragOver += DragFeedback;
        PreviewDragLeave += (_, _) => HideNotice();
        PreviewDrop += (_, e) =>
        {
            e.Handled = true;
            e.Effects = AcceptDrop(e.Data, e.AllowedEffects, e.GetPosition(Strip).X);
        };
    }

    void HideNotice()
    {
        dismiss.Stop();
        DragLayer.Children.Remove(marker);
        dropNotice.IsOpen = false;
        Surface.SetResourceReference(Border.BorderBrushProperty, "DockRim");
    }

    void DragFeedback(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = Pins.Effect(e.Data, e.AllowedEffects);
        dismiss.Stop();
        bool valid = e.Effects != DragDropEffects.None;
        Surface.SetResourceReference(Border.BorderBrushProperty, valid ? "DockCpu" : "DockRim");
        var pointer = e.GetPosition(Strip);
        var (hover, region) = Destination(pointer);
        TrackPinGroup(valid && region == 0 ? hover : null, Environment.TickCount64);
        var (target, side) = Insertion(pointer.X);
        ShowMarker(valid ? target : null, side);
        notice.Text = valid ? "Release to pin to ResDock" : "Drag files, folders or shortcuts from Explorer";
        dropNotice.IsOpen = true;
    }

    // A drop on the strip inserts between blocks. Only dropping into a popup adds group members.
    (Tile? target, int side) Insertion(double x)
    {
        Tile? last = null;
        foreach (Tile tile in Apps.Children)
        {
            if (x < tile.TranslatePoint(new Point(tile.ActualWidth / 2, 0), Strip).X)
                return (tile, -1);
            last = tile;
        }
        return (last, 1);
    }

    bool InsertPins(List<string> added, double? x)
    {
        if (x == null || Apps.Children.Count == 0) return Edit(p => p.AddRange(added));
        var (target, side) = Insertion(x.Value);
        var blocks = CurrentBlocks();
        int index = side < 0 ? blocks.FindIndex(b => b[0] == target) : blocks.Count;
        // Dropping an already running app also pins it. Remove its old session slot.
        var incoming = added.ToHashSet(comparer);
        IEnumerable<string> Paths(IEnumerable<Tile[]> items) =>
            items.SelectMany(b => b).Select(t => t.ItemPath).Where(p => !incoming.Contains(p));
        var order = Paths(blocks.Take(index)).Concat(added).Concat(Paths(blocks.Skip(index))).ToArray();
        return SaveOrder(order, pins.Concat(added).ToHashSet(comparer), overlay.Groups);
    }

    internal DragDropEffects AcceptDrop(IDataObject data, DragDropEffects allowed, double? x = null, Tile? group = null)
    {
        EndPinHover();
        HideNotice();
        var effect = Pins.Effect(data, allowed);
        try
        {
            var batch = effect == DragDropEffects.None ? new Pins.Batch([], 0, 1) : Pins.ReadDrop(data, pins);
            if (batch.Added.Count == 0) effect = DragDropEffects.None;
            else if (!(group == null ? InsertPins(batch.Added, x) : AddToGroup(group, batch.Added))) return DragDropEffects.None;
            else if (Latest != null)
            {
                var last = Apps.Children.Cast<Tile>().FirstOrDefault(t => t.ItemPath.Equals(batch.Added[^1], StringComparison.OrdinalIgnoreCase));
                last?.BringIntoView();
            }
            notice.Text = batch.Message;
        }
        catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException or ArgumentException)
        {
            effect = DragDropEffects.None;
            notice.Text = "Unable to read the dropped items";
        }
        dropNotice.IsOpen = true;
        dismiss.Start();
        return effect;
    }
}
