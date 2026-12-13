using System.Text.Json;
namespace ResDock;

// Windows pins form a separate layer. Automatic updates never write pins.txt.
internal sealed class PinOverlay
{
    internal record Layout(string[] Order, string[] Hidden, string[][]? Groups = null,
        Dictionary<string, string>? Names = null);

    internal Layout Capture() => new(Visible.ToArray(), [], Groups, layout.Names);
    internal void RestoreGroups(Layout saved)
    {
        // A workspace can regroup current pins, never resurrect or remove a pin.
        var remaining = Visible.ToHashSet(cmp);
        var groups = new List<string[]>();
        var names = new Dictionary<string, string>(cmp);
        foreach (var group in saved.Groups ?? [])
        {
            var members = group.Where(remaining.Remove).ToArray();
            if (members.Length < 2) continue;
            groups.Add(members);
            if (saved.Names?.TryGetValue(group[0], out var name) == true) names[members[0]] = name;
        }
        foreach (var group in Groups)
        {
            var extra = group.Where(p => !Visible.Contains(p, cmp) || !saved.Order.Contains(p, cmp)).ToArray();
            if (extra.Length < 2) continue;
            groups.Add(extra);
            names[extra[0]] = GroupName(group[0]);
        }
        SaveLayout(layout with { Groups = groups.ToArray(), Names = names });
    }

    internal string GroupName(string member)
    {
        var group = Groups.FirstOrDefault(g => g.Contains(member, cmp));
        return group == null ? "" : layout.Names?.GetValueOrDefault(group[0]) ?? "";
    }

    internal void Rename(string member, string name)
    {
        var group = Groups.First(g => g.Contains(member, cmp));
        var names = new Dictionary<string, string>(layout.Names ?? [], cmp);
        if (name.Length == 0) names.Remove(group[0]);
        else names[group[0]] = name;
        SaveLayout(layout with { Names = names });
    }

    internal string[][] Groups => layout.Groups ?? [];
    readonly string layoutFile;
    readonly Pins store;
    readonly StringComparer cmp = StringComparer.OrdinalIgnoreCase;
    Layout layout = new([], []);
    PinSnapshot? source;
    internal List<string> Manual { get; private set; }
    internal List<string> Visible { get; } = [];
    readonly Dictionary<string, WindowsPin> imports = new(StringComparer.OrdinalIgnoreCase);
    internal bool Imported(string path) => imports.ContainsKey(path);
    internal string LaunchPath(string path) => imports.GetValueOrDefault(path)?.Launch ?? path;
    internal bool Enabled { get; private set; }

    internal PinOverlay(Pins store)
    {
        this.store = store;
        Manual = store.Load();
        layoutFile = store.LayoutFile;
        try
        {
            if (File.Exists(layoutFile) && JsonSerializer.Deserialize<Layout>(File.ReadAllText(layoutFile))
                is { Order: not null, Hidden: not null } saved)
                layout = saved with { Groups = saved.Groups?.Where(g => g is { Length: > 1 } &&
                    g.All(p => !string.IsNullOrWhiteSpace(p))).ToArray() };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        Visible.AddRange(Manual);
    }

    internal void Enable(bool value)
    {
        Enabled = value;
        Rebuild();
    }

    string Key(string path) => source?.ManualKeys.GetValueOrDefault(path) ?? path;
    static bool Equivalent(WindowsPin pin, HashSet<string> known) =>
        known.Contains(pin.Key) || known.Contains(pin.Launch) || known.Contains(pin.Path) ||
        (pin.Executable != null && known.Contains(pin.Executable));

    internal void Update(PinSnapshot snapshot)
    {
        if (!Enabled || ReferenceEquals(source, snapshot)) return;
        source = snapshot;
        // An observed Windows unpin ends the local exclusion. A later re-pin
        // is a fresh action. Never infer removals from an incomplete read.
        if (layout.Hidden.Length > 0)
        {
            var present = snapshot.Items.Select(i => i.Key).ToHashSet(cmp);
            var hidden = layout.Hidden.Where(present.Contains).ToArray();
            if (hidden.Length != layout.Hidden.Length)
                SaveLayout(layout with { Hidden = hidden });
        }
        Rebuild();
    }

    void Rebuild()
    {
        imports.Clear();
        Visible.Clear();
        Visible.AddRange(Manual);
        if (!Enabled || source == null) return;
        var known = Manual.Concat(Manual.Select(Key)).Concat(layout.Hidden).ToHashSet(cmp);
        foreach (var item in source.Items)
        {
            if (Equivalent(item, known)) continue;
            known.Add(item.Key);
            known.Add(item.Path);
            if (item.Executable != null) known.Add(item.Executable);
            imports.Add(item.Path, item);
            Visible.Add(item.Path);
        }
        if (layout.Order.Length == 0) return;
        var order = layout.Order.Where(p => Visible.Contains(p, cmp)).Concat(Visible).Distinct(cmp).ToArray();
        Visible.Clear();
        Visible.AddRange(order);
    }

    void SaveLayout(Layout next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(layoutFile)!);
        File.WriteAllText(layoutFile + ".tmp", JsonSerializer.Serialize(next));
        File.Move(layoutFile + ".tmp", layoutFile, true);
        layout = next;
    }

    internal void Edit(List<string> next, string[][]? groups = null)
    {
        var manual = next.Where(p => !imports.ContainsKey(p)).ToList();
        var hidden = layout.Hidden.ToHashSet(cmp);
        foreach (var removed in Visible.Except(next, cmp))
        {
            if (source == null) continue;
            var keys = new HashSet<string>(cmp) { removed, Key(removed) };
            foreach (var item in source.Items.Where(i => Equivalent(i, keys))) hidden.Add(item.Key);
        }
        foreach (var added in next.Except(Visible, cmp)) hidden.Remove(Key(added));
        bool moved = next.Count == Visible.Count && !Visible.SequenceEqual(next, cmp);
        var order = groups != null || moved || layout.Order.Length > 0 ? next.ToArray() : layout.Order;
        var previous = layout;
        bool changed = !previous.Order.SequenceEqual(order, cmp) || !hidden.SetEquals(previous.Hidden);
        var removedPaths = Visible.Except(next, cmp).ToHashSet(cmp);
        if (groups == null && removedPaths.Count > 0)
            groups = Groups.Select(g => g.Where(p => !removedPaths.Contains(p)).ToArray())
                .Where(g => g.Length > 1).ToArray();
        changed |= groups != null;
        if (changed)
        {
            // Carry a name through reordering, merging and removal of the first member.
            var names = new Dictionary<string, string>(cmp);
            foreach (var group in groups ?? Groups)
            {
                // A single transferred member must not bring its old group's name along.
                var name = group.Select(p => Groups.FirstOrDefault(g => g.Contains(p, cmp)))
                    .OfType<string[]>().Distinct().Where(g => g.Intersect(group, cmp).Take(2).Count() == 2)
                    .Select(g => GroupName(g[0])).FirstOrDefault(n => n.Length > 0);
                if (name != null) names[group[0]] = name;
            }
            SaveLayout(new(order, hidden.ToArray(), groups ?? Groups, names));
        }
        try
        {
            if (!Manual.SequenceEqual(manual, cmp)) store.Save(manual);
        }
        catch
        {
            if (changed) SaveLayout(previous);
            throw;
        }
        Manual = manual;
        Rebuild();
    }
}

public partial class DockWindow
{
    bool readingPins;
    PinSnapshot? applied;

    void SetPinSync(bool enabled)
    {
        overlay.Enable(enabled && windowsPins != null);
        if (Latest != null) RenderApps(Latest);
        if (IsLoaded) PollPins();
    }

    async void PollPins()
    {
        if (windowsPins == null || !overlay.Enabled || readingPins || openMenus != 0 || dragging != null) return;
        readingPins = true;
        try
        {
            var manual = overlay.Manual.ToArray();
            var result = await Task.Run(() => windowsPins.Read(manual));
            if (result == null || result == applied || !IsLoaded || !overlay.Enabled || openMenus != 0 || dragging != null ||
                !overlay.Manual.SequenceEqual(manual, comparer)) return;
            overlay.Update(result);
            applied = result;
            if (Latest != null) RenderApps(Latest);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException
            or ArgumentException or InvalidOperationException or System.Security.SecurityException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // Retain the last good projection while Explorer or its links are being updated.
            System.Diagnostics.Debug.WriteLine(e.Message);
        }
        finally { readingPins = false; }
    }
}
