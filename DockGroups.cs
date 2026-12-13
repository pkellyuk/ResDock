using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ResDock;

partial class Tile
{
    readonly Grid normal;
    readonly Image? artwork;
    internal Tile[] Members { get; private set; } = [];

    internal FrameworkElement Mini(double size) => artwork != null
        ? new Image { Source = artwork.Source, Width = size, Height = size }
        : new TextBlock { Text = Label[..1], FontSize = size * .75, Width = size, TextAlignment = TextAlignment.Center };

    internal string GroupName { get; private set; } = "";

    internal void Display(Tile[] members, nint foreground, string title)
    {
        if (members.Length > 1)
        {
            Opacity = 1;
            if (members.Any(t => t.Windows.Any(w => w.Handle == foreground)))
                SetResourceReference(BackgroundProperty, "DockSelected");
        }
        if (Members.SequenceEqual(members) && GroupName == title) return;
        GroupName = title;
        Members = members;
        if (members.Length == 1)
        {
            Content = normal;
            ToolTip = tip;
            AutomationProperties.SetName(this, Label);
            return;
        }
        string name = (title.Length == 0 ? "Group" : title) + " · " + string.Join(", ", members.Select(t => t.Label));
        AutomationProperties.SetName(this, name);
        ToolTip = null;
        var grid = new UniformGrid { Rows = 2, Columns = 2, Width = 44, Height = 44 };
        foreach (var t in members.Take(4))
            grid.Children.Add(new StackPanel { Children = { t.Mini(16), t.GroupMeters(compact: true) } });
        var frame = new Border { CornerRadius = new(11), Padding = new(3), Child = grid };
        frame.SetResourceReference(BackgroundProperty, "DockTrack");
        Content = frame;
    }
}

public partial class DockWindow
{
    readonly Dictionary<string, Tile> tiles = new(StringComparer.OrdinalIgnoreCase);
    // Running-only positions last for this session. Only pins go to disk.
    string[] sessionOrder = [];

    List<Tile[]> Blocks(List<string> order)
    {
        var available = order.ToHashSet(comparer);
        var membership = new Dictionary<string, string[]>(comparer);
        foreach (var group in overlay.Groups)
            foreach (var path in group)
                if (pins.Contains(path, comparer)) membership[path] = group;
        List<Tile[]> result = [];
        foreach (var path in sessionOrder.Concat(order))
        {
            if (!available.Remove(path)) continue;
            var block = new List<Tile> { tiles[path] };
            if (membership.TryGetValue(path, out var group))
                foreach (var other in group)
                    if (membership.ContainsKey(other) && available.Remove(other)) block.Add(tiles[other]);
            result.Add(block.ToArray());
        }
        return result;
    }

    Tile? hoverCandidate, previewOwner;
    GroupPopup? previewGroup;
    long enteredAt;
    long? leftAt;

    void CheckGroupHover()
    {
        if (pinCandidate != null) return;
        if (!options.HoverGroups && previewGroup == null && hoverCandidate == null) return;
        Tile? hit = Apps.IsMouseOver && Opacity > 0 && dragging == null &&
            Mouse.LeftButton == MouseButtonState.Released && Mouse.RightButton == MouseButtonState.Released
            ? Apps.Children.Cast<Tile>().FirstOrDefault(t => t.IsMouseOver && t.Members.Length > 1)
            : null;
        bool inside = previewGroup is { } popup && (popup.IsMouseOver || popup.IsMouseCaptureWithin ||
            popup.Heading.IsKeyboardFocused || InGroupGap(popup));
        UpdateGroupHover(Environment.TickCount64, hit, inside);
    }

    bool InGroupGap(GroupPopup popup)
    {
        if (previewOwner == null || !previewOwner.IsLoaded) return false;
        var point = Desktop.Pointer();
        var top = previewOwner.PointToScreen(new Point());
        var right = previewOwner.PointToScreen(new Point(previewOwner.ActualWidth, 0));
        var bottom = popup.PointToScreen(new Point(0, popup.ActualHeight));
        return point.X >= top.X && point.X < right.X && point.Y >= bottom.Y && point.Y < top.Y;
    }

    internal void UpdateGroupHover(long now, Tile? hit, bool inside)
    {
        if (!options.HoverGroups || openMenus > openGroups || (openGroups > 0 && previewGroup == null))
            hit = null;
        if (hoverCandidate != hit)
        {
            hoverCandidate = hit;
            enteredAt = now;
        }
        if (previewGroup != null)
        {
            if (options.HoverGroups && (inside || hit == previewOwner))
            {
                leftAt = null;
                return;
            }
            leftAt ??= now;
            if (options.HoverGroups && now - leftAt.Value < 280) return;
            previewGroup.Close();
        }
        if (hit != null && openMenus == 0 && now - enteredAt >= 220)
            OpenGroup(hit, hover: true);
    }

    internal GroupPopup OpenGroup(Tile owner, bool hover = false)
    {
        var menu = new GroupPopup(owner.GroupName, owner.Members.Length, name =>
        {
            try { overlay.Rename(owner.ItemPath, name); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notice.Text = "Could not save group name";
                dropNotice.IsOpen = true;
                dismiss.Start();
                return false;
            }
            owner.Display(owner.Members, CurrentApp(), name);
            return true;
        }) { Owner = this, Topmost = true, ShowActivated = !hover };
        if (hover)
        {
            previewGroup = menu;
            previewOwner = owner;
            leftAt = null;
        }
        EnableGroupDrop(menu, owner);
        var grid = menu.Icons;
        foreach (var member in owner.Members)
        {
            var label = new TextBlock { Text = member.Label, MaxWidth = 84, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 5, 0, 0), FontSize = 12 };
            var button = new Button { Width = 92, Height = 76, Style = (Style)FindResource(typeof(Button)),
                ToolTip = member.Label, Content = new StackPanel { Children = { member.Mini(36), member.GroupMeters(), label } } };
            AutomationProperties.SetName(button, member.Label);
            button.Click += (_, _) =>
            {
                menu.Close();
                if (member.Windows.Count > 1) AppMenu(member, owner);
                else Switch(member);
            };
            button.PreviewMouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                menu.Close();
                AppMenu(member, owner);
            };
            EnableMemberDrag(menu, button, member, () => owner, next =>
            {
                owner = next;
                if (previewGroup == menu) previewOwner = next;
            });
            grid.Children.Add(button);
        }
        var anchor = owner.PointToScreen(new Point(owner.ActualWidth / 2, 0));
        var dpi = VisualTreeHelper.GetDpi(this);
        var area = CurrentWorkArea();
        menu.Left = Math.Clamp(anchor.X / dpi.DpiScaleX - menu.Width / 2, area.Left, Math.Max(area.Left, area.Right - menu.Width));
        menu.SizeChanged += (_, _) => menu.Top = Math.Max(area.Top, anchor.Y / dpi.DpiScaleY - menu.ActualHeight - 10);
        void Dismiss(object sender, MouseButtonEventArgs e)
        {
            if (!hover && owner.IsMouseOver) e.Handled = true;
            menu.Close();
        }
        PreviewMouseDown += Dismiss;
        openMenus++;
        openGroups++;
        menu.Closed += (_, _) =>
        {
            if (previewGroup == menu)
            {
                previewGroup = null;
                previewOwner = null;
            }
            PreviewMouseDown -= Dismiss;
            openMenus--;
            openGroups--;
            if (IsLoaded) Topmost = KeepDockAbove;
        };
        Topmost = true;
        Opacity = 1;
        Desktop.RaiseDock(dockHandle);
        menu.Show();
        return menu;
    }

    void ManageGroup(Tile owner)
    {
        var menu = Popup(owner);
        Add(menu, "Ungroup all", () => Separate(owner, null));
        foreach (var member in owner.Members)
            Add(menu, "Move out · " + member.Label, () => Separate(owner, member));
        menu.Items.Add(new Separator());
        AddMoves(menu, owner);
        ShowDockMenu(menu, owner.GroupName.Length == 0 ? "Unnamed group" : owner.GroupName);
    }

    internal void Separate(Tile owner, Tile? member)
    {
        var blocks = CurrentBlocks();
        int index = blocks.IndexOf(owner.Members);
        blocks.RemoveAt(index);
        if (member == null) blocks.InsertRange(index, owner.Members.Select(t => new[] { t }));
        else
        {
            blocks.Insert(index, owner.Members.Where(t => t != member).ToArray());
            blocks.Insert(index + 1, [member]);
        }
        SaveBlocks(blocks);
    }

    List<Tile[]> CurrentBlocks() => Apps.Children.Cast<Tile>().Select(t => t.Members).ToList();

    void AddMoves(ContextMenu menu, Tile owner)
    {
        int i = Apps.Children.IndexOf(owner);
        if (i > 0) Add(menu, "Move left", () => Move(owner, (Tile)Apps.Children[i - 1], -1));
        if (i + 1 < Apps.Children.Count) Add(menu, "Move right", () => Move(owner, (Tile)Apps.Children[i + 1], 1));
    }

    internal void Move(Tile source, Tile target, int side)
    {
        if (source == target) return;
        var blocks = CurrentBlocks();
        if (!blocks.Remove(source.Members)) return;
        int index = blocks.IndexOf(target.Members);
        if (index < 0) return;
        if (side == 0) blocks[index] = [..target.Members, ..source.Members];
        else blocks.Insert(index + (side > 0 ? 1 : 0), source.Members);
        SaveBlocks(blocks);
    }

    bool SaveBlocks(List<Tile[]> blocks)
    {
        var order = blocks.SelectMany(b => b).Select(t => t.ItemPath).ToArray();
        var groups = blocks.Where(b => b.Length > 1).Select(b => b.Select(t => t.ItemPath).ToArray()).ToList();
        var pinned = pins.Concat(groups.SelectMany(g => g)).ToHashSet(comparer);
        // Preserve Windows members that are temporarily absent while sync is off.
        foreach (var old in overlay.Groups)
        {
            var absent = old.Where(p => !pinned.Contains(p)).ToArray();
            if (absent.Length == 0) continue;
            int match = groups.FindIndex(g => g.Intersect(old, comparer).Any());
            if (match >= 0) groups[match] = [..groups[match], ..absent];
            else if (old.Count(pinned.Contains) <= 1) groups.Add(old);
        }
        return SaveOrder(order, pinned, groups.ToArray());
    }

    bool SaveOrder(string[] order, HashSet<string> pinned, string[][] groups)
    {
        var previous = sessionOrder;
        sessionOrder = order;
        if (Edit(p => { p.Clear(); p.AddRange(order.Where(pinned.Contains)); }, groups)) return true;
        sessionOrder = previous;
        return false;
    }
}
