using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace ResDock;

internal static class Maintenance
{
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResDock");
    internal const int Schema = 1;
    internal static void Backup(string root)
    {
        if (!Directory.Exists(root)) return;
        var destination = Path.Combine(root, "backups", "before-v1");
        if (File.Exists(Path.Combine(destination, "complete"))) return;
        var files = Directory.EnumerateFiles(root).Where(path => Path.GetExtension(path) is ".json" or ".grid" or ".stacks" ||
            Path.GetFileName(path) is "identity.bin" or "pins.txt").ToArray();
        if (files.Length == 0) return;
        Directory.CreateDirectory(destination);
        foreach (var path in files)
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) continue;
            string target = Path.Combine(destination, Path.GetFileName(path));
            File.Copy(path, target, true);
        }
        File.WriteAllText(Path.Combine(destination, "complete"), DateTime.UtcNow.ToString("O"));
    }

    internal static void Export(string output, string root)
    {
        using var zip = ZipFile.Open(output, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("environment.json").Open()))
        {
            writer.Write(JsonSerializer.Serialize(new
            {
                Version = typeof(Program).Assembly.GetName().Version?.ToString(),
                Windows = Environment.OSVersion.Version.ToString(),
                Runtime = Environment.Version.ToString(),
                Monitors = Desktop.Displays().Select(d => new { d.Primary, d.Scale, d.Bounds.Width, d.Bounds.Height })
            }));
        }
        foreach (string name in new[] { "dock", "desktop", "files", "transfer" })
        {
            var file = Path.Combine(root, name + "-health.log");
            if (!File.Exists(file)) continue;
            using var writer = new StreamWriter(zip.CreateEntry(Path.GetFileName(file)).Open());
            foreach (string line in File.ReadLines(file).TakeLast(250))
                if (!line.Contains('\\') && !line.Contains('/') && !line.Contains('@')) writer.WriteLine(line);
        }
    }
}

public partial class SettingsWindow
{
    void ExportDiagnostics(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { FileName = $"ResDock-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            Filter = "ZIP archive|*.zip", Title = "Save local diagnostics" };
        if (picker.ShowDialog(this) != true) return;
        var temp = picker.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Maintenance.Export(temp, Maintenance.Root);
            File.Move(temp, picker.FileName, true);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Export failed"); }
        finally { try { File.Delete(temp); } catch (IOException) { } }
    }

    void ResetAppearance(object sender, RoutedEventArgs e) => Populate(Values with
    {
        Theme = "Blue", GlassTransparency = 22, FollowAccent = false, Height = 76, Gap = 12,
        Accent = "", Spacing = 0, Zoom = 0, Motion = 130, CustomIcons = false
    });
    void ResetPlacement(object sender, RoutedEventArgs e) => Populate(Values with
    {
        Monitor = "", ScreenEdge = false, Dodge = false, StayOnTop = true, StartReduction = 20, HideTaskbar = false
    });
}
