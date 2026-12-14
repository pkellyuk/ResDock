using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Runtime.InteropServices;

namespace ResDock;

internal partial class FileView
{
    readonly Stack<(string? Path, Peer? Peer)> history = new();

    QuickLook? preview;
    internal void PreviewItem(Row row)
    {
        if (row.Deleted != null) { ShowDeleted(row); return; }
        preview?.Close();
        if (!Items.Items.Contains(row)) return;
        var window = preview = new QuickLook(dock, peer, Items.Items.Cast<Row>().ToArray(), row, selected =>
        {
            if (!Items.Items.Contains(selected)) return;
            Items.SelectedItem = selected;
            Items.ScrollIntoView(selected);
        }) { Owner = Host };
        window.Closed += (_, _) => preview = null;
        window.Show();
    }

    void Back(object sender, RoutedEventArgs e)
    {
        if (history.TryPop(out var previous))
        {
            forward.Push((path, peer));
            Navigate(previous.Path, previous.Peer, remember: false);
        }
    }

    void Quick(object sender, RoutedEventArgs e)
    {
        var name = (string)((Button)sender).Tag;
        Navigate(name == "Downloads"
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name)
            : Environment.GetFolderPath(Enum.Parse<Environment.SpecialFolder>(name)));
    }

    void Search(object sender, TextChangedEventArgs e) => ApplyFilter();
    void ApplyFilter()
    {
        if (Items == null) return;
        var search = Query.Text.Trim();
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Items.Items.Filter = search.Length == 0 ? null : o =>
            o is Row row && (row.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) || row.Label?.Tag.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true);
        EmptyBinMessage.Visibility = InBin && Items.ItemsSource != null && Items.Items.Count == 0 && search.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = $"{Items.Items.Count} items" + (peer != null ? "    ·    Paired device" : "");
    }

    static string DeletedDetails(Row row) =>
        $"{row.Name}\n{row.Detail}\n\nOriginal location\n{row.OriginalFolder}\n\nDate deleted\n{row.When}";

    void ShowDeleted(Row row) => MessageBox.Show(Host, DeletedDetails(row), "Recycle Bin");

    void EmptyBin(object sender, RoutedEventArgs e)
    {
        if (!InBin) return;
        try { RecycleBin.Empty(Host, dock.RefreshBin); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    async void RestoreDeleted(object sender, RoutedEventArgs e)
    {
        if (!InBin || !RestoreButton.IsEnabled) return;
        string[] ids = Items.SelectedPaths;
        if (ids.Length == 0) return;
        RestoreButton.IsEnabled = false;
        try { await Task.Run(() => RecycleBin.Restore(ids)); }
        catch (Exception ex) { MessageBox.Show(Host, ex.Message, "Restore from Recycle Bin"); }
        finally { dock.RefreshBin(); }
    }

    internal ContextMenu ContextFor(Row? row, Action<string, Action>? collect = null)
    {
        var menu = DockWindow.FileMenu(Items);
        int version = revision;
        void Add(string label, Action action)
        {
            void Execute()
            {
                if (revision != version || row != null && !Items.SelectedItems.Contains(row))
                { Status.Text = "The selection changed. Choose the command again."; return; }
                try { action(); }
                catch (Exception ex) { Status.Text = ex.Message; }
            }
            if (collect == null) DockWindow.Add(menu, label, Execute);
            else collect(label, Execute);
        }
        if (InBin)
        {
            if (row != null)
            {
                if (!Items.SelectedItems.Contains(row)) Items.SelectedItem = row;
                Add("Restore", () => RestoreDeleted(this, new()));
                Add("Properties", () => ShowDeleted(row));
            }
            else Add("Empty Recycle Bin…", () => EmptyBin(this, new()));
            Add("Refresh", Refresh);
            return menu;
        }
        if (row != null)
        {
            if (!Items.SelectedItems.Contains(row)) Items.SelectedItem = row;
            var target = row.File.FullPath;
            Add(peer != null && !row.File.Folder ? "Download" : "Open", () => Open(row));
            Add("Quick Look    Space", () => PreviewItem(row));
            if (dock.HasDesktop && row.File.Folder) Add("Show as desktop portal", () => dock.PinPortal(target, peer));
            if (row.File.Folder) Add("Open in new tab", () => Host.NewTab(target, peer));
            if (row.File.Folder) Add("Open in other pane", () => Host.OtherPane().Navigate(target, peer));
            if (row.File.Folder) Add("Open in new window", () => dock.Browse(target, peer));
            menu.Items.Add(new Separator());
            if (dock.CanShare && path != "") Add("Add to transfer shelf", () => dock.Collect(peer, Selected().Paths));
            if (path != "") Add("Copy", () => Copy(this, new RoutedEventArgs()));
            if (Host.SplitVisible && path != "")
            {
                Add("Copy to other pane    Ctrl+F5", () => SendAcross(false));
                Add("Move to other pane    F6", () => SendAcross(true));
            }
            Add("Copy path", () => Clipboard.SetText(target));
            if (row.File.Folder) Add("Paste here", () =>
            {
                if (Read(Clipboard.GetDataObject(), copied) is { } s) Transfer(s, row, null);
            });
            if (peer == null)
            {
                if (dock.HasDesktop) Add("Add to ResDock desktop", () => dock.PinDesktop(target));
                if (path != "") Add("Create shortcut here", () => { CreateShortcut(target, Destination); Refresh(); });
                if (dock.CanShare && path != "") Add("Send to nearby device…", () => dock.Nearby(Selected().Paths));
            }
            if (path != "") Add("Tags and colours…", LabelMenu);
            if (path != "" && Items.SelectedItems.Count > 1) Add("Batch rename…", BatchRename);
            if (path != "" && Items.SelectedItems.Count == 1)
            {
                menu.Items.Add(new Separator());
                Add("Rename", () => Change("rename"));
                Add(peer == null ? "Move to Recycle Bin…" : "Delete permanently…", () => Change("delete"));
            }
            Add("Properties", () => MessageBox.Show(Host,
                $"{row.Name}\n{target}\n\n{row.Detail}\n{peer?.Name ?? Environment.MachineName}" +
                (row.File.Modified > 0 ? $"\nModified {new DateTime(row.File.Modified, DateTimeKind.Utc).ToLocalTime():g}" : ""),
                "Properties"));
        }
        else
        {
            if (path != "")
            {
                Add("New folder…", () => Change("folder"));
                Add("Paste", () => Paste(this, new RoutedEventArgs()));
                Add("Paste with options…", () =>
                {
                    if (Read(Clipboard.GetDataObject(), copied) is not { } selection) return;
                    var options = DockWindow.FileMenu(Items);
                    void Policy(string label, Conflict policy) => DockWindow.Add(options, label,
                        () => dock.CopyFiles(selection.Peer, selection.Paths, peer, Destination, conflict: policy));
                    Policy("Keep both", Conflict.KeepBoth);
                    Policy("Skip existing names", Conflict.Skip);
                    Policy("Merge folders and keep both files", Conflict.Merge);
                    Policy("Replace files and keep backups", Conflict.Replace);
                    dock.ShowDockMenu(options, "Paste");
                });
                if (peer == null)
                    Add("New shortcut…", () =>
                    {
                        var picker = new Microsoft.Win32.OpenFileDialog();
                        if (picker.ShowDialog(Host) == true) { CreateShortcut(picker.FileName, Destination); Refresh(); }
                    });
            }
            if (dock.HasDesktop && path != "") Add("Show as desktop portal", () => dock.PinPortal(Destination, peer));
            if (undo.Count > 0) Add("Undo rename    Ctrl+Z", UndoCommand);
            Add("Refresh", Refresh);
            Add("New window", () => dock.Browse(path, peer));
        }
        return menu;
    }

    void RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var row = Hit(e.OriginalSource);
        dock.ShowDockMenu(ContextFor(row), row?.Name ?? Heading.Text);
    }

    internal static string? FolderTarget(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        object? shell = null, link = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            link = ((dynamic)shell).CreateShortcut(path);
            string target = ((dynamic)link).TargetPath;
            if (string.IsNullOrEmpty(target) || !string.IsNullOrEmpty((string)((dynamic)link).Arguments)) return null;
            return Directory.Exists(FileHost.Local(target)) ? target : null;
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        { return null; }
        finally
        {
            if (link != null) Marshal.ReleaseComObject(link);
            if (shell != null) Marshal.ReleaseComObject(shell);
        }
    }

    internal static string CreateShortcut(string target, string parent)
    {
        target = FileHost.Local(target);
        parent = FileHost.Local(parent);
        string stem = Path.GetFileNameWithoutExtension(target) + " - Shortcut";
        var name = Path.Combine(parent, stem + ".lnk");
        for (int i = 2; Path.Exists(name); i++) name = Path.Combine(parent, $"{stem} ({i}).lnk");
        var temp = Path.Combine(parent, $".resdock-{Guid.NewGuid():N}.lnk");
        object? shell = null, link = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            link = ((dynamic)shell).CreateShortcut(temp);
            ((dynamic)link).TargetPath = target;
            ((dynamic)link).WorkingDirectory = Path.GetDirectoryName(target);
            ((dynamic)link).Save();
            File.Move(temp, name);
            return name;
        }
        finally
        {
            if (link != null) Marshal.ReleaseComObject(link);
            if (shell != null) Marshal.ReleaseComObject(shell);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
