using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Runtime.InteropServices;

namespace ResDock;

internal partial class FileView
{
    readonly Stack<(string? Path, Peer? Peer)> history = new();

    void Back(object sender, RoutedEventArgs e)
    {
        if (history.TryPop(out var previous))
            Navigate(previous.Path, previous.Peer, remember: false);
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
            o is Row row && row.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase);
        Status.Text = $"{Items.Items.Count} items" + (peer != null ? "    ·    Paired device" : "");
    }

    internal ContextMenu ContextFor(Row? row)
    {
        var menu = DockWindow.FileMenu(Items);
        void Add(string label, Action action) => DockWindow.Add(menu, label, () =>
        {
            try { action(); }
            catch (Exception ex) { Status.Text = ex.Message; }
        });
        if (row != null)
        {
            if (!Items.SelectedItems.Contains(row)) Items.SelectedItem = row;
            var target = row.File.FullPath;
            Add(peer != null && !row.File.Folder ? "Download" : "Open", () => Open(row));
            if (row.File.Folder) Add("Open in new window", () => dock.Browse(target, peer));
            menu.Items.Add(new Separator());
            if (path != "") Add("Copy", () => Copy(this, new RoutedEventArgs()));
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
            if (path != "" && Items.SelectedItems.Count == 1)
            {
                menu.Items.Add(new Separator());
                Add("Rename", () => Change("rename"));
                Add("Delete…", () => Change("delete"));
            }
            Add("Properties", () => MessageBox.Show(this,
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
                if (peer == null)
                    Add("New shortcut…", () =>
                    {
                        var picker = new Microsoft.Win32.OpenFileDialog();
                        if (picker.ShowDialog(this) == true) { CreateShortcut(picker.FileName, Destination); Refresh(); }
                    });
            }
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
