using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ResDock;

static partial class Desktop
{
    internal const string AppsPrefix = @"shell:AppsFolder\";
    internal static bool IsPackage(string path) => path.StartsWith(AppsPrefix, StringComparison.OrdinalIgnoreCase)
        && path.Contains('!') && path[AppsPrefix.Length..].All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '!');

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public nint Text; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }
    [DllImport("shell32")] static extern int SHGetPropertyStoreForWindow(nint hwnd, ref Guid iid, out IPropertyStore store);
    [DllImport("ole32")] static extern int PropVariantClear(ref PropVariant value);
    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int GetApplicationUserModelId(nint handle, ref uint length, [Out] StringBuilder id);
    [DllImport("user32")] static extern bool EnumChildWindows(nint hwnd, Visitor callback, nint arg);

    internal static string? ProcessApp(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == 0) return null;
        try
        {
            uint size = 256;
            var id = new StringBuilder((int)size);
            return GetApplicationUserModelId(h, ref size, id) == 0 && id.Length > 0 ? AppsPrefix + id : null;
        }
        finally { CloseHandle(h); }
    }

    internal static string? FrameApp(nint hwnd, uint owner)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) == 0)
        {
            try
            {
                var key = new PropertyKey { Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
                store.GetValue(ref key, out var value);
                try
                {
                    if (value.Type == 31 && Marshal.PtrToStringUni(value.Text) is string id && IsPackage(AppsPrefix + id))
                        return AppsPrefix + id;
                }
                finally { PropVariantClear(ref value); }
            }
            catch (COMException) { }
            finally { Marshal.ReleaseComObject(store); }
        }
        string? child = null;
        EnumChildWindows(hwnd, (h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != owner) child = ProcessApp(pid);
            return child == null;
        }, 0);
        return child;
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(nint context, ref Guid handler, ref Guid iid, out nint result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct IconSize { public int X, Y; }
    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageFactory { void GetImage(IconSize size, uint flags, out nint bitmap); }
    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateItemFromParsingName(string name, nint context, ref Guid iid, out IShellItem item);
    [DllImport("gdi32")] static extern bool DeleteObject(nint handle);

    internal static (string Name, ImageSource? Icon) AppInfo(string path)
    {
        string label = path.Split('!').Last();
        var iid = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(path, 0, ref iid, out var item) != 0) return (label, null);
        try
        {
            item.GetDisplayName(0, out string name);
            if (!string.IsNullOrWhiteSpace(name)) label = name;
            ((IImageFactory)item).GetImage(new IconSize { X = 64, Y = 64 }, 4, out var handle);
            try
            {
                var bitmap = Imaging.CreateBitmapSourceFromHBitmap(handle, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                return (label, bitmap);
            }
            finally { DeleteObject(handle); }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException) { return (label, null); }
        finally { Marshal.ReleaseComObject(item); }
    }
}
