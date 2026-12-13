using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace ResDock;

public partial class DockWindow
{
    readonly DispatcherTimer pinTimer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    Tile? pinCandidate;
    long pinEntered;
    GroupPopup? pinPreview;

    internal void TrackPinGroup(Tile? group, long now)
    {
        if (!options.HoverGroups || !options.SpringFolders || group?.Members.Length < 2) group = null;
        if (group != pinCandidate)
        {
            EndPinHover();
            if (group == null || openMenus != 0) return;
            pinCandidate = group;
            pinEntered = now;
            pinTimer.Start();
        }
        if (group == null || pinPreview != null || now - pinEntered < options.SpringDelay || openMenus != 0) return;
        var popup = pinPreview = OpenGroup(group, hover: true);
        popup.Closed += (_, _) =>
        {
            if (pinPreview == popup) { pinPreview = null; EndPinHover(); }
        };
        notice.Text = "Drop inside the open group to add pins";
    }

    void CheckPinHover(object? sender, EventArgs args)
    {
        if (!Shell.LeftDown || Keyboard.IsKeyDown(Key.Escape) || pinCandidate is not { IsLoaded: true } owner)
        { EndPinHover(); return; }
        var point = Desktop.Pointer();
        if (pinPreview is { } popup && (new Rect(popup.RenderSize).Contains(popup.PointFromScreen(point)) || InGroupGap(popup))) return;
        if (!new Rect(owner.RenderSize).Contains(owner.PointFromScreen(point))) { EndPinHover(); return; }
        TrackPinGroup(owner, Environment.TickCount64);
    }

    internal void EndPinHover()
    {
        pinTimer.Stop();
        pinCandidate = null;
        var popup = pinPreview;
        pinPreview = null;
        popup?.Close();
    }

    void EnableGroupDrop(GroupPopup popup, Tile owner)
    {
        popup.AllowDrop = true;
        popup.PreviewDragOver += (_, e) =>
        {
            e.Handled = true;
            e.Effects = Pins.Effect(e.Data, e.AllowedEffects);
            popup.Icons.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty,
                e.Effects == DragDropEffects.None ? "DockTrack" : "DockSelected");
        };
        popup.PreviewDragLeave += (_, _) => popup.Icons.ClearValue(System.Windows.Controls.Panel.BackgroundProperty);
        popup.PreviewDrop += (_, e) =>
        {
            e.Handled = true;
            popup.Close();
            e.Effects = AcceptDrop(e.Data, e.AllowedEffects, group: owner);
        };
    }

    bool AddToGroup(Tile owner, List<string> added)
    {
        if (!Apps.Children.Contains(owner) || owner.Members.Length < 2) return false;
        var groups = overlay.Groups.ToArray();
        int index = Array.FindIndex(groups, g => g.Contains(owner.ItemPath, comparer));
        if (index < 0) return false;
        var before = groups[index];
        groups[index] = before.Concat(added).Distinct(comparer).ToArray();
        int last = pins.FindLastIndex(p => before.Contains(p, comparer));
        if (last < 0) return false;
        var order = pins.ToList();
        order.InsertRange(last + 1, added);
        return SaveOrder(order.ToArray(), order.ToHashSet(comparer), groups);
    }
}
