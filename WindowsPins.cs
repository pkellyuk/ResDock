using Microsoft.Win32;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace ResDock;

// Key is for comparisons, Path groups tiles, and Launch preserves the original link.
internal record WindowsPin(string Key, string Path, string Launch, string? Executable = null);
internal record PinSnapshot(List<WindowsPin> Items, Dictionary<string, string> ManualKeys, int SourceCount);

internal sealed class WindowsPins(Func<byte[]?>? readFavorites = null)
{
    internal const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
    [DllImport("shell32", ExactSpelling = true)]
    static extern int SHGetNameFromIDList(byte[] pidl, uint flags, [MarshalAs(UnmanagedType.LPWStr)] out string name);

    // Explorer's private Favorites format is version dependent. Require complete
    // records, valid SHITEMID boundaries and a final sentinel before calling Shell.
    internal static List<byte[]>? Parse(byte[] bytes)
    {
        List<byte[]> rows = [];
        int i = 0;
        while (i < bytes.Length)
        {
            if (bytes[i] == 255) return i == bytes.Length - 1 ? rows : null;
            if (bytes[i] != 0 || bytes.Length - i < 5 || rows.Count >= 1024) return null;
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i + 1));
            i += 5;
            if (size < 4 || size > bytes.Length - i || size > 65536) return null;
            int end = i + size - 2;
            for (int j = i; j < end;)
            {
                int length = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(j));
                if (length < 2 || length > end - j) return null;
                j += length;
            }
            if (bytes[end] != 0 || bytes[end + 1] != 0) return null;
            rows.Add(bytes[i..(end + 2)]);
            i += size;
        }
        return null;
    }

    static string? PackageExecutable(dynamic shell, string id)
    {
        dynamic? folder = null, app = null;
        try
        {
            folder = shell.NameSpace("shell:AppsFolder");
            app = folder?.ParseName(id);
            string? root = app?.ExtendedProperty("System.AppUserModel.PackageInstallPath") as string;
            if (string.IsNullOrEmpty(root)) return null;
            string manifest = Path.Combine(root, "AppxManifest.xml");
            if (!File.Exists(manifest)) return null;
            var node = XDocument.Load(manifest).Descendants().FirstOrDefault(x => x.Name.LocalName == "Application"
                && string.Equals((string?)x.Attribute("Id"), id.Split('!').Last(), StringComparison.OrdinalIgnoreCase));
            string? exe = (string?)node?.Attribute("Executable");
            return string.IsNullOrEmpty(exe) ? null : Path.GetFullPath(exe, root);
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException) { return null; }
        finally { Release(app); Release(folder); }
    }

    static void Release(object? item)
    {
        if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
    }

    internal static WindowsPin Link(string file, string? target, string? args, string? appId)
    {
        args = args?.Trim() ?? "";
        if (appId == "Microsoft.Windows.Explorer" && string.IsNullOrEmpty(args) && !Path.IsPathFullyQualified(target ?? ""))
            target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (appId != null && Desktop.IsPackage(Desktop.AppsPrefix + appId) && args.Length == 0)
            return new(Desktop.AppsPrefix + appId, Desktop.AppsPrefix + appId, file);
        if (string.IsNullOrEmpty(target) || !Path.IsPathFullyQualified(target)) return new(file, file, file);
        target = Path.GetFullPath(target);
        // Explorer's default browser pin may include launch-origin metadata.
        if (args == "--profile-directory=Default --source-shortcut-location=taskbar" && appId == "MSEdge") args = "";
        if (args.Length > 0) return new(target + "|" + args, file, file);
        return new(target, target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : file, file);
    }

    static WindowsPin Resolve(dynamic shell, string file)
    {
        if (!file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return new(file, file, file);
        dynamic? folder = null, item = null;
        try
        {
            folder = shell.NameSpace(Path.GetDirectoryName(file));
            item = folder?.ParseName(Path.GetFileName(file));
            if (item == null) return new(file, file, file);
            return Link(file, item.ExtendedProperty("System.Link.TargetParsingPath") as string,
                item.ExtendedProperty("System.Link.Arguments") as string, item.ExtendedProperty("System.AppUserModel.ID") as string);
        }
        catch (COMException) { return new(file, file, file); }
        finally { Release(item); Release(folder); }
    }

    // Resolve only the executable for metrics. Keep the original link for launching.
    internal static Dictionary<string, string> MeterTargets(string[] links)
    {
        var targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (links.Length == 0) return targets;
        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            if (shell != null)
                foreach (var link in links)
                {
                    var target = Resolve(shell, link).Key.Split('|', 2)[0];
                    if (Pins.IsApp(target)) targets[link] = target;
                }
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        finally { Release(shell); }
        return targets;
    }

    internal static byte[]? ReadFavorites()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: false);
        return key?.GetValue("Favorites") as byte[];
    }

    internal static PinSnapshot? ResolveSnapshot(byte[] data, string[] manual)
    {
        var rows = Parse(data);
        if (rows == null) return null;
        var cmp = StringComparer.OrdinalIgnoreCase;
        var keys = new Dictionary<string, string>(cmp);
        List<WindowsPin> items = [];
        object? shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
        if (shell == null) return null;
        try
        {
            foreach (var bytes in rows)
            {
                if (SHGetNameFromIDList(bytes, 0x80028000, out string name) != 0 || string.IsNullOrWhiteSpace(name))
                    return null;
                string package = Desktop.AppsPrefix + name;
                if (Desktop.IsPackage(package))
                    items.Add(new(package, package, package, PackageExecutable(shell, name)));
                else if (Path.IsPathFullyQualified(name) && (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".url", StringComparison.OrdinalIgnoreCase)))
                    items.Add(Resolve(shell, name));
            }
            foreach (var path in manual) keys[path] = Resolve(shell, path).Key;
            return new(items, keys, rows.Count);
        }
        finally { Release(shell); }
    }

    byte[]? previous;
    string[]? lastManual;
    PinSnapshot? last;
    long refreshAt;
    internal PinSnapshot? Read(string[] manual)
    {
        var data = readFavorites == null ? ReadFavorites() : readFavorites();
        if (data == null) return null;
        if (previous != null && data.AsSpan().SequenceEqual(previous) && lastManual!.SequenceEqual(manual)
            && Environment.TickCount64 < refreshAt) return last;
        var snapshot = ResolveSnapshot(data, manual);
        if (snapshot == null) return null;
        previous = data;
        lastManual = manual;
        refreshAt = Environment.TickCount64 + 30000;
        return last = snapshot;
    }
}
