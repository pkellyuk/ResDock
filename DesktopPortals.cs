using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ResDock;

internal partial class ThisPcIcon
{
    string PortalFile => Path.ChangeExtension(file, ".portals.json");
    internal IEnumerable<FolderPortal> Portals => Board.Children.OfType<FolderPortal>();
    internal bool SavePortals()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PortalFile)!);
            File.WriteAllText(PortalFile + ".tmp", JsonSerializer.Serialize(Portals.Select(p => p.Layout)));
            File.Move(PortalFile + ".tmp", PortalFile, true);
            return true;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Save desktop portals"); return false; }
    }
    void LoadPortals()
    {
        try
        {
            if (!File.Exists(PortalFile)) return;
            foreach (var item in JsonSerializer.Deserialize<PortalLayout[]>(File.ReadAllText(PortalFile)) ?? [])
            {
                if (item == null || (item.Query == null && (item.Folder.Length < 3 || !Path.IsPathFullyQualified(item.Folder) ||
                    !char.IsAsciiLetter(item.Folder[0])))) continue;
                Board.Children.Add(new FolderPortal(this, dock, item));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
    }
    internal void AddPortal(string path, Peer? peer, Point? where = null, string? query = null) => Run(() =>
    {
        if (string.IsNullOrWhiteSpace(path) && query == null) return;
        int offset = Portals.Count() % 6 * 28;
        var p = where ?? new Point(140 + offset, 32 + offset);
        var portal = new FolderPortal(this, dock, new(path, peer?.Id, peer?.Name ?? "This PC", p.X, p.Y, Query: query));
        Board.Children.Add(portal);
        SavePortals();
    });
    internal void RemovePortal(FolderPortal portal)
    {
        Board.Children.Remove(portal);
        SavePortals();
    }
    internal void AddShortcut(string path) => Run(() => Pin(path));
    internal void RefreshPortals()
    {
        foreach (var portal in Portals) portal.Refresh();
    }
    static bool InsidePortal(object source)
    {
        for (var item = source as DependencyObject; item is Visual; item = VisualTreeHelper.GetParent(item))
            if (item is FolderPortal) return true;
        return false;
    }
}
