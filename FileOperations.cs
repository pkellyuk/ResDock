using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualBasic.FileIO;

namespace ResDock;

internal sealed record RenameStep(FileEntry Before, string NewName)
{
    internal string Target => Path.Combine(Path.GetDirectoryName(Before.FullPath)!, NewName);
}

internal partial class FileView
{
    readonly Stack<(Peer? Peer, List<RenameStep> Steps)> undo = [];
    bool changing;

    internal static RenameStep[] PlanRename(FileEntry[] input, string pattern)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return input.Select((entry, index) =>
        {
            var stem = entry.Folder ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
            var ext = entry.Folder ? "" : Path.GetExtension(entry.Name);
            var next = pattern.Replace("{n}", (index + 1).ToString("D2")).Replace("{name}", stem) + ext;
            var step = new RenameStep(entry, FileHost.Leaf(next));
            if (!names.Add(step.Target)) throw new IOException("Each item needs a unique name. Include {n} in the pattern.");
            return step;
        }).ToArray();
    }

    internal async Task RenameSet(Peer? device, IReadOnlyList<RenameStep> steps)
    {
        if (changing || steps.Count == 0) return;
        changing = true;
        var reverse = new List<RenameStep>();
        try
        {
            foreach (var step in steps)
            {
                if (step.Before.FullPath == step.Target) continue;
                await dock.Request(device, new("rename", step.Before.FullPath, step.NewName));
                reverse.Add(new(step.Before with { FullPath = step.Target }, step.Before.Name));
                MoveTag(device, step.Before.FullPath, step.Target);
            }
        }
        finally
        {
            if (reverse.Count > 0) { reverse.Reverse(); undo.Push((device, reverse)); }
            changing = false;
            Refresh();
        }
    }

    internal async Task UndoRename()
    {
        if (changing || !undo.TryPeek(out var operation)) return;
        changing = true;
        try
        {
            while (operation.Steps.Count > 0)
            {
                var step = operation.Steps[0];
                var info = (await dock.Request(operation.Peer, new("info", step.Before.FullPath))).Items!.Single();
                if (info.Modified != step.Before.Modified || info.Length != step.Before.Length || info.Folder != step.Before.Folder)
                    throw new IOException("Undo stopped because the item has changed.");
                await dock.Request(operation.Peer, new("rename", step.Before.FullPath, step.NewName));
                operation.Steps.RemoveAt(0);
                MoveTag(operation.Peer, step.Before.FullPath, step.Target);
            }
            undo.Pop();
            Refresh();
        }
        finally { changing = false; }
    }
    async void UndoCommand()
    {
        try { await UndoRename(); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    async void BatchRename()
    {
        var device = peer;
        var rows = Items.SelectedItems.Cast<Row>().Select(r => r.File).ToArray();
        if (InBin || path == "" || rows.Length == 0) return;
        var pattern = Microsoft.VisualBasic.Interaction.InputBox("Use {name} for the original name and {n} for a number.\nFile extensions are preserved.", "Batch rename", "{n} - {name}").Trim();
        if (pattern.Length == 0) return;
        try
        {
            var plan = PlanRename(rows, pattern);
            var lines = string.Join("\n", plan.Take(15).Select(step => $"{step.Before.Name}  →  {step.NewName}"));
            if (plan.Length > 15) lines += $"\n… and {plan.Length - 15} more";
            if (MessageBox.Show(Host, lines, $"Rename {plan.Length} items on {device?.Name ?? "this PC"}?",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
                await RenameSet(device, plan);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    void SendAcross(bool move)
    {
        var selection = Selected();
        if (!Host.SplitVisible || selection.Paths.Length == 0 || path == "") { Status.Text = "Open split view and select items inside a folder."; return; }
        var target = Host.OtherPane();
        if (target.InBin || target.Folder == "" || target.Items.ItemsSource == null) { Status.Text = "Choose a destination folder in the other pane."; return; }
        var device = target.Device;
        var folder = target.Destination;
        if (move && device?.Id == selection.Peer?.Id && selection.Paths.Any(p => string.Equals(Path.GetDirectoryName(p), folder, StringComparison.OrdinalIgnoreCase)))
        { Status.Text = "The items are already in that folder."; return; }
        if (move && MessageBox.Show(Host, $"Move {selection.Paths.Length} items to {device?.Name ?? "this PC"} · {folder}?\nSource files will be removed after content verification.",
            "Move to other pane", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        dock.CopyFiles(selection.Peer, selection.Paths, device, folder, move: move);
    }

    static void Recycle(string target)
    {
        var local = FileHost.Local(target);
        if (Path.GetDirectoryName(local) == null) throw new IOException("Cannot remove a drive.");
        if (Directory.Exists(local))
            FileSystem.DeleteDirectory(local, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        else FileSystem.DeleteFile(local, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
    }

    static string LabelKey(Peer? device, string path) => (device?.Id ?? "local") + "|" + path.ToUpperInvariant();
    void MoveTag(Peer? device, string previous, string next)
    {
        if (dock.Library.Labels.Remove(LabelKey(device, previous), out var label))
        {
            dock.Library.Labels[LabelKey(device, next)] = label;
            dock.SaveLibrary();
        }
    }
    void ApplyLabel(string? tag, string color)
    {
        foreach (var item in Items.SelectedItems.Cast<Row>())
        {
            var key = LabelKey(peer, item.File.FullPath);
            if (string.IsNullOrWhiteSpace(tag)) dock.Library.Labels.Remove(key);
            else dock.Library.Labels[key] = new(tag, color);
        }
        dock.SaveLibrary();
        Refresh();
    }

    void LabelMenu()
    {
        var menu = DockWindow.FileMenu(Items);
        foreach (var (tag, color) in new[] { ("Important", "#F46769"), ("Work", "#48A8FF"), ("Personal", "#A884FF"),
                     ("Review", "#F2B342"), ("Done", "#48BD89") })
            DockWindow.Add(menu, "●  " + tag, () => ApplyLabel(tag, color));
        DockWindow.Add(menu, "Custom tag…", () =>
        {
            string label = Microsoft.VisualBasic.Interaction.InputBox("Tag", "Custom tag").Trim();
            if (label.Length != 0) ApplyLabel(label, "#60C7CF");
        });
        DockWindow.Add(menu, "Clear label", () => ApplyLabel(null, ""));
        dock.ShowDockMenu(menu, "Labels");
    }

    internal static HashSet<string> Different(IEnumerable<Row> source, IEnumerable<Row> destination)
    {
        var lookup = destination.ToLookup(r => r.Name, StringComparer.OrdinalIgnoreCase);
        return source.Where(row => !lookup[row.Name].Any(other => row.File.Folder == other.File.Folder &&
            (row.File.Folder || row.File.Length == other.File.Length && row.File.Modified == other.File.Modified)))
            .Select(row => row.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
    internal void Compare(FileView other)
    {
        if (Items.ItemsSource == null || other.Items.ItemsSource == null) { Status.Text = "Wait for both folders to load."; return; }
        var diff = Different(Items.Items.Cast<Row>(), other.Items.Items.Cast<Row>());
        Items.UnselectAll();
        foreach (var row in Items.Items.Cast<Row>().Where(r => diff.Contains(r.File.FullPath)).Take(500))
            Items.SelectedItems.Add(row);
        Status.Text = $"{diff.Count} unique or changed by name, size or time · current level only" + (diff.Count > 500 ? " · first 500 selected" : "");
    }
}
