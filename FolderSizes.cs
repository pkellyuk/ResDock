using System.ComponentModel;
using System.Windows;

namespace ResDock;

internal record FolderSize(long Bytes, bool Partial);

internal sealed partial class FileHost
{
    static FileEntry DriveEntry(DriveInfo drive)
    {
        var entry = new FileEntry(drive.Name, true, 0, 0);
        try { return entry with { Capacity = drive.TotalSize, Free = drive.AvailableFreeSpace }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return entry; }
    }

    static FolderSize MeasureFolder(string path, CancellationToken token)
    {
        if (Path.GetPathRoot(path) == path) throw new IOException("Select a folder inside a drive.");
        long bytes = 0;
        bool partial = false;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(path));
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                folder.Refresh();
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) { partial = true; continue; }
                foreach (var entry in folder.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) { partial = true; continue; }
                    if (entry is DirectoryInfo sub) pending.Push(sub);
                    else if (entry is FileInfo file) bytes = checked(bytes + file.Length);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (folder.FullName == path) throw;
                partial = true;
            }
        }
        return new(bytes, partial);
    }
}

internal partial class FileView
{
    internal sealed partial record Row : INotifyPropertyChanged
    {
        // Mutable scan results and binding subscriptions must not affect selection or portal comparisons.
        public bool Equals(Row? other) => other != null && File == other.File && Icon == other.Icon &&
            Alias == other.Alias && Label == other.Label && Deleted == other.Deleted;
        public override int GetHashCode() => HashCode.Combine(File, Icon, Alias, Label, Deleted);
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool HasCapacity => File.Capacity > 0;
        public double UsedPercent => HasCapacity ? Math.Clamp(100d * (1 - (double)File.Free / File.Capacity), 0, 100) : 0;
        public bool LowSpace => UsedPercent >= 90;
        public string Space => $"{FormatBytes(File.Free)} free of {FormatBytes(File.Capacity)}";
        public long SortSize => HasCapacity ? File.Capacity : measured?.Bytes ?? File.Length;
        FolderSize? measured;
        public string? ScanText { get; private set; }
        internal void SetSize(FolderSize? size, string? status = null)
        {
            measured = size;
            ScanText = size == null ? status : (size.Partial ? "≥ " : "") + FormatBytes(size.Bytes);
            PropertyChanged?.Invoke(this, new(nameof(Detail)));
            PropertyChanged?.Invoke(this, new(nameof(ScanText)));
            PropertyChanged?.Invoke(this, new(nameof(SortSize)));
        }
        static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
        static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
            return $"{value:N1} {Units[unit]}";
        }
    }

    CancellationTokenSource? sizeScan;
    void StopSizes()
    {
        sizeScan?.Cancel();
        sizeScan = null;
    }

    void ToggleSizes(object sender, RoutedEventArgs e)
    {
        StopSizes();
        if (FolderSizes.IsChecked == true) StartSizes();
        else if (Items.ItemsSource is Row[] rows)
        {
            foreach (var row in rows)
                if (row.ScanText != null) row.SetSize(null);
            RefreshSizeOrder();
        }
    }

    void RefreshSizeOrder()
    {
        if (Items.Items.SortDescriptions.Any(s => s.PropertyName == nameof(Row.SortSize))) Items.Items.Refresh();
        UpdateInspector();
    }

    async void StartSizes()
    {
        if (FolderSizes.IsChecked != true || InBin || path == "" || Items.ItemsSource is not Row[] rows) return;
        using var scan = sizeScan = new CancellationTokenSource();
        try
        {
            foreach (var row in rows)
            {
                if (!row.File.Folder) continue;
                row.SetSize(null, "Scanning…");
                try
                {
                    var result = await dock.Request(peer, new("folder-size", row.File.FullPath), scan.Token);
                    if (scan.IsCancellationRequested) return;
                    row.SetSize(result.Size, "Unavailable");
                }
                catch (Exception)
                {
                    if (scan.IsCancellationRequested) return;
                    row.SetSize(null, "Unavailable");
                }
                if (ReferenceEquals(Items.SelectedItem, row)) UpdateInspector();
            }
            RefreshSizeOrder();
        }
        finally { if (sizeScan == scan) sizeScan = null; }
    }
}
