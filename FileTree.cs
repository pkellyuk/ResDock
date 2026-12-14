using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ResDock;

internal partial class FileView
{
    void RebuildTree()
    {
        if (Tree == null) return;
        Tree.Items.Clear();
        Tree.Items.Add(Branch("This PC", "", null));
        foreach (var device in dock.Peers) Tree.Items.Add(Branch(device.Name, "", device));
    }
    TreeViewItem Branch(string title, string folder, Peer? device)
    {
        var node = new TreeViewItem { Header = title, ToolTip = folder, Tag = device?.Id };
        node.SetResourceReference(ForegroundProperty, "DockText");
        node.Items.Add("Loading…");
        node.Selected += (_, e) => { e.Handled = true; Navigate(folder, device); };
        node.Expanded += async (_, e) =>
        {
            if (e.OriginalSource != node) return;
            e.Handled = true;
            try
            {
                var list = (await dock.Request(device, new("list", folder))).Items!;
                if (!node.IsExpanded) return;
                node.Items.Clear();
                foreach (var entry in list.Where(f => f.Folder).Take(200))
                    node.Items.Add(Branch(entry.Name, entry.FullPath, device));
            }
            catch (Exception ex) { node.Items.Clear(); node.Items.Add("Unavailable"); Status.Text = ex.Message; }
        };
        node.Collapsed += (_, e) =>
        {
            if (e.OriginalSource != node) return;
            node.Items.Clear();
            node.Items.Add("Loading…");
        };
        return node;
    }

    static readonly Dictionary<(string, long, long), ImageSource> thumbnails = [];
    static readonly SemaphoreSlim thumbSlots = new(2);
    async void Thumbnail(object sender, RoutedEventArgs e)
    {
        if (sender is not Image target || target.DataContext is not Row row || row.Deleted != null || peer != null || row.File.Folder ||
            row.File.Length is 0 or > FileHost.Chunk || row.Extension is not ("PNG" or "JPG" or "JPEG" or "GIF" or "BMP")) return;
        var file = row.File;
        var key = (file.FullPath, file.Modified, file.Length);
        int version = revision;
        if (thumbnails.TryGetValue(key, out var previous)) { target.Source = previous; return; }
        await thumbSlots.WaitAsync();
        try
        {
            if (version != revision || !target.IsVisible || !ReferenceEquals(target.DataContext, row)) return;
            var bitmap = await Task.Run(() =>
            {
                using var stream = File.OpenRead(FileHost.Local(file.FullPath));
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if ((long)frame.PixelWidth * frame.PixelHeight > 50000000) return null;
                stream.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = stream;
                image.CacheOption = BitmapCacheOption.OnLoad;
                if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = 140;
                else image.DecodePixelHeight = 140;
                image.EndInit();
                image.Freeze();
                return image;
            });
            if (bitmap == null || revision != version || !ReferenceEquals(target.DataContext, row)) return;
            if (thumbnails.Count >= 128) thumbnails.Remove(thumbnails.Keys.First());
            thumbnails[key] = bitmap;
            target.Source = bitmap;
        }
        catch (Exception) { /* Unsupported thumbnails keep their normal icon. */ }
        finally { thumbSlots.Release(); }
    }
}
