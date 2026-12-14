using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ResDock;

internal partial class FileView
{
    readonly DispatcherTimer spring = new() { Interval = TimeSpan.FromMilliseconds(65) };
    ListBoxItem? highlighted;
    Row? hovering;
    long enterAt;
    sealed record SpringStart(string? Path, Peer? Device, string Query, int HistoryCount,
        (string? Path, Peer? Peer)[] Forward);
    SpringStart? start;
    Point? openedAt;

    void TrackFolder(DragEventArgs e)
    {
        if (!dock.SpringFolders || e.Effects == DragDropEffects.None) return;
        var point = e.GetPosition(this);
        if (openedAt is Point previous && (point - previous).Length < 6) return;
        openedAt = null;
        var row = Hit(e.OriginalSource);
        if (row?.File.Folder != true || (dragged?.Value.Peer?.Id == peer?.Id &&
            dragged?.Value.Paths.Contains(row.File.FullPath, StringComparer.OrdinalIgnoreCase) == true))
            row = null;
        if (hovering == row) return;
        ClearHighlight();
        if (row == null) return;
        hovering = row;
        highlighted = Items.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
        highlighted?.SetResourceReference(BackgroundProperty, "DockSelected");
        enterAt = Environment.TickCount64 + dock.SpringDelay;
        spring.Start();
    }

    void ClearHighlight()
    {
        highlighted?.ClearValue(BackgroundProperty);
        highlighted = null;
        hovering = null;
        if (start == null) spring.Stop();
    }

    void SpringTick(object? sender, EventArgs e)
    {
        if (!IsLoaded || !Shell.LeftDown || Keyboard.IsKeyDown(Key.Escape))
        {
            EndSpring(false);
            return;
        }
        var point = PointFromScreen(Desktop.Pointer());
        if (!new Rect(RenderSize).Contains(point)) { EndSpring(false); return; }
        if (hovering == null) return;
        if (Hit(InputHitTest(point) ?? this) != hovering) { ClearHighlight(); return; }
        if (Environment.TickCount64 < enterAt) return;
        EnterSpring(hovering, point);
    }

    internal void EnterSpring(Row folderRow, Point point)
    {
        if (!folderRow.File.Folder || !Items.Items.Contains(folderRow)) return;
        var folder = folderRow.File.FullPath;
        start ??= new(path, peer, Query.Text, history.Count, forward.ToArray());
        ClearHighlight();
        openedAt = point;
        Navigate(folder, peer);
    }

    internal void EndSpring(bool dropped)
    {
        spring.Stop();
        ClearDropHint();
        ClearHighlight();
        openedAt = null;
        var origin = start;
        start = null;
        if (dropped || origin == null) return;
        while (history.Count > origin.HistoryCount) history.Pop();
        forward.Clear();
        foreach (var next in origin.Forward.Reverse()) forward.Push(next);
        Navigate(origin.Path, origin.Device, false, restorePosition: false);
        Query.Text = origin.Query;
    }
}
