using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace ResDock;

internal partial class QuickLook : Window
{
    readonly FileSession session;
    readonly FileView.Row[] items;
    readonly Peer? device;
    readonly Action<FileView.Row> select;
    CancellationTokenSource? loading;
    int index;

    internal QuickLook(FileSession session, Peer? device, FileView.Row[] items, FileView.Row initial, Action<FileView.Row> select)
    {
        InitializeComponent();
        this.session = session;
        this.items = items;
        this.device = device;
        this.select = select;
        index = Math.Max(0, Array.IndexOf(items, initial));
        Loaded += (_, _) => Step(0);
        Closed += (_, _) => { loading?.Cancel(); Player.Close(); };
    }

    internal const int MaxText = 128 * 1024;
    internal static int ReadSize(FileEntry file)
    {
        if (file.Folder) return 0;
        return Path.GetExtension(file.Name).ToLowerInvariant() switch
        {
            ".pdf" or ".jpeg" or ".jpg" or ".png" or ".gif" or ".bmp" or ".tif" or ".tiff" =>
                file.Length <= FileHost.Chunk ? (int)file.Length : 0,
            ".txt" or ".log" or ".md" or ".csv" or ".json" or ".xml" or ".ini" or ".yaml" or ".yml" or
            ".cs" or ".cpp" or ".h" or ".py" or ".js" or ".ts" or ".css" or ".html" or ".xaml" or ".ps1" or
            ".sql" or ".rs" or ".toml" or ".bat" or ".sh" => (int)Math.Min(file.Length, MaxText),
            _ => 0
        };
    }

    internal static object Decode(string name, byte[] bytes, int maxWidth = 1800, int maxHeight = 1400)
    {
        if (Path.GetExtension(name).ToLowerInvariant() is not (".jpeg" or ".jpg" or ".png" or ".gif" or ".bmp" or ".tif" or ".tiff"))
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
            var value = reader.ReadToEnd();
            if (value.Contains('\0')) throw new IOException("Binary data");
            return value;
        }
        using var source = new MemoryStream(bytes);
        var frame = BitmapFrame.Create(source, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if ((long)frame.PixelHeight * frame.PixelWidth > 50000000) throw new IOException("Image exceeds the preview limit.");
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.StreamSource = new MemoryStream(bytes);
        if (frame.PixelWidth >= frame.PixelHeight) picture.DecodePixelWidth = Math.Min(maxWidth, frame.PixelWidth);
        else picture.DecodePixelHeight = Math.Min(maxHeight, frame.PixelHeight);
        picture.EndInit();
        picture.Freeze();
        return picture;
    }

    internal async void Step(int direction)
    {
        loading?.Cancel();
        using var current = loading = new CancellationTokenSource();
        index = (index + items.Length + direction) % items.Length;
        var row = items[index];
        var file = row.File;
        select(row);
        NameLabel.Text = file.Name;
        Origin.Text = $"{device?.Name ?? "This PC"}   ·   {Path.GetDirectoryName(file.FullPath)}";
        PositionLabel.Text = $"{index + 1} / {items.Length}";
        Details.Text = file.Detail + (file.Modified > 0 ? $"   ·   {new DateTime(file.Modified, DateTimeKind.Utc).ToLocalTime():g}" : "");
        Player.Close();
        playing = false;
        media = null;
        Play.Content = "\uE768";
        Play.Visibility = Visibility.Collapsed;
        Picture.Source = null;
        Document.Text = "";
        Document.Visibility = Visibility.Collapsed;
        Fallback.Visibility = Visibility.Visible;
        Artwork.Content = row;
        Notice.Text = file.Folder ? "Folder" : file.Length == 0 ? "Empty file" : "File details only";
        try
        {
            if (device == null && !file.Folder && file.Length > 0 && Path.GetExtension(file.Name).ToLowerInvariant()
                is ".mp4" or ".m4v" or ".mp3" or ".wav" or ".m4a")
            {
                media = new Uri(FileHost.Local(file.FullPath));
                Notice.Text = "Press Play to preview";
                Play.Visibility = Visibility.Visible;
                return;
            }
            int size = ReadSize(file);
            if (size == 0) return;
            Notice.Text = "Loading preview…";
            var data = await session.Request(device, new("read", file.FullPath, Length: file.Length,
                Size: size, Modified: file.Modified), current.Token);
            bool pdf = Path.GetExtension(file.Name).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
            var content = pdf ? await Task.Run(() => FirstPage(data.Data!, current.Token), current.Token)
                : await Task.Run(() => Decode(file.FullPath, data.Data!), current.Token);
            if (current.IsCancellationRequested) return;
            if (pdf) Details.Text += "   ·   First page";
            if (content is BitmapImage image) Picture.Source = image;
            else
            {
                Document.Visibility = Visibility.Visible;
                Document.Text = (string)content;
                Document.ScrollToHome();
                if (size < file.Length) Details.Text += "   ·   First 128 KiB";
            }
            Fallback.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) { if (!current.IsCancellationRequested) Notice.Text = "Preview unavailable · " + ex.Message; }
        finally { if (loading == current) loading = null; }
    }

    internal static async Task<BitmapImage> FirstPage(byte[] bytes, CancellationToken ct)
    {
        using var source = new MemoryStream(bytes);
        using var input = source.AsRandomAccessStream();
        var document = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(input).AsTask(ct);
        using var page = document.GetPage(0);
        using var output = new MemoryStream();
        using var stream = output.AsRandomAccessStream();
        double scale = 1500 / Math.Max(page.Size.Width, page.Size.Height);
        await page.RenderToStreamAsync(stream, new Windows.Data.Pdf.PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Clamp(Math.Round(page.Size.Width * scale), 1, 1500),
            DestinationHeight = (uint)Math.Clamp(Math.Round(page.Size.Height * scale), 1, 1500)
        }).AsTask(ct);
        return (BitmapImage)Decode("page.bmp", output.ToArray(), 1500, 1500);
    }

    Uri? media;
    bool playing;
    void Playback(object sender, RoutedEventArgs e)
    {
        if (media == null) return;
        if (playing) Player.Pause();
        else
        {
            Fallback.Visibility = Visibility.Collapsed;
            if (Player.Source != media) Player.Source = media;
            Player.Play();
        }
        playing = !playing;
        Play.Content = playing ? "\uE769" : "\uE768";
    }
    void Ended(object sender, RoutedEventArgs e)
    {
        Player.Stop();
        playing = false;
        Play.Content = "\uE768";
    }
    void Failed(object sender, ExceptionRoutedEventArgs e)
    {
        if (media == null) return;
        Fallback.Visibility = Visibility.Visible;
        Play.Visibility = Visibility.Collapsed;
        Notice.Text = "Media preview unavailable";
    }

    void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.Space) Close();
        else if (e.Key is Key.Left or Key.Up) Step(-1);
        else if (e.Key is Key.Right or Key.Down) Step(1);
        else return;
        e.Handled = true;
    }
    void Next(object sender, RoutedEventArgs e) => Step(1);
    void Previous(object sender, RoutedEventArgs e) => Step(-1);
    void Dismiss(object sender, RoutedEventArgs e) => Close();
    void MoveWindow(object sender, MouseButtonEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
}
