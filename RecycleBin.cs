using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ResDock;

internal static class RecycleBin
{
    internal const string Location = "shell:RecycleBinFolder";
    internal sealed record Entry(string Name, string From);

    // Only pass managed snapshots to WPF. The shell path identifies a particular
    // deletion, even when several items have the same original name and folder.
    static void Visit(Func<dynamic, bool> visit, CancellationToken token)
    {
        object? shell = null, folder = null, items = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
            folder = ((dynamic)shell).NameSpace(10); // ssfBITBUCKET
            if (folder == null) throw new IOException("Windows could not open the Recycle Bin.");
            items = ((dynamic)folder).Items();
            for (int i = (int)((dynamic)items).Count - 1; i >= 0; i--)
            {
                token.ThrowIfCancellationRequested();
                object? item = ((dynamic)items).Item(i);
                if (item == null) continue;
                try { if (!visit(item)) break; }
                finally { Marshal.ReleaseComObject(item); }
            }
        }
        finally
        {
            if (items != null) Marshal.ReleaseComObject(items);
            if (folder != null) Marshal.ReleaseComObject(folder);
            if (shell != null) Marshal.ReleaseComObject(shell);
        }
    }

    internal static FileView.Row[] List(CancellationToken token)
    {
        List<FileView.Row> rows = [];
        Visit(item =>
        {
            string id = item.Path;
            string name = item.ExtendedProperty("System.FileName") as string ?? item.Name;
            string from = item.ExtendedProperty("System.Recycle.DeletedFrom") as string ?? "";
            long date = item.ExtendedProperty("System.Recycle.DateDeleted") is DateTime deleted
                ? deleted.ToUniversalTime().Ticks : 0;
            long size = item.ExtendedProperty("System.Size") is ulong bytes ? (long)bytes : 0;
            rows.Add(new(new(id, (bool)item.IsFolder, size, date), null, Deleted: new(name, from)));
            return true;
        }, token);
        return rows.OrderByDescending(r => r.File.Modified).ToArray();
    }

    internal static void Restore(string[] ids)
    {
        var remaining = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Visit(item =>
        {
            if (remaining.Remove((string)item.Path)) item.InvokeVerb("undelete");
            return remaining.Count != 0;
        }, default);
        if (remaining.Count > 0) throw new IOException("Some selected items are no longer in the Recycle Bin.");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(nint owner, string? root, uint flags);

    internal static void Empty(Window owner, Action refresh)
    {
        bool any = false;
        Visit(_ => { any = true; return false; }, default);
        if (!any)
        {
            refresh();
            MessageBox.Show(owner, "The Recycle Bin is already empty.", "Recycle Bin");
            return;
        }
        if (MessageBox.Show(owner, "Permanently delete all items in the Recycle Bin on all drives? This cannot be undone.",
            "Empty Recycle Bin", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        const uint NoConfirmation = 1;
        int result = SHEmptyRecycleBin(new WindowInteropHelper(owner).Handle, null, NoConfirmation);
        refresh();
        Marshal.ThrowExceptionForHR(result);
    }
}

internal sealed partial class FileSession
{
    internal void RefreshBin()
    {
        if (role == "desktop") pipe!.Send(new("refresh-bin"));
        foreach (var pane in browsers.SelectMany(w => w.Panes).Where(p => p.InBin).ToArray()) pane.Refresh();
    }
}
