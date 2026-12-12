using System.Windows.Media.Imaging;
namespace ResDock;

static class AppTest
{
    public static int Run()
    {
        var log = Path.Combine(Path.GetTempPath(), "ResDock-apps.txt");
        File.WriteAllText(log, "");
        // Inspect live frames without activating apps or switching virtual desktops.
        var frames = Desktop.Enumerate(includeCloaked: true).Where(w => Desktop.IsPackage(w.Path)).ToList();
        var ids = frames.Select(w => w.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var sampler = new Sampler();
        sampler.Read(ids);
        Thread.Sleep(600);
        var s = sampler.Read(ids);
        bool ok = ids.Length > 0;
        foreach (var w in frames)
        {
            var (name, icon) = Desktop.AppInfo(w.Path);
            var usage = s.Stats.GetValueOrDefault(w.Path);
            var tile = new Tile(w.Path);
            tile.Update(s with { Windows = frames }, w.Handle);
            bool pass = icon != null && usage?.Bytes > 0 && tile.Label == name &&
                tile.Windows.Contains(w) && tile.Windows.All(other => other.Path == w.Path);
            ok &= pass;
            File.AppendAllText(log, $"{(pass ? "PASS" : "FAIL")} {w.Handle} {name} {icon?.Width} {usage}\n");
            if (icon is BitmapSource bmp)
            {
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using var stream = File.Create(Path.Combine(Path.GetTempPath(), $"ResDock-icon-{w.Handle}.png"));
                png.Save(stream);
            }
        }
        return ok ? 0 : 14;
    }
}
