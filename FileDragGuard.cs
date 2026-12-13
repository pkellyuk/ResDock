using System.Runtime.InteropServices;

namespace ResDock;

// An OLE drag can miss button-up and stop pumping WPF dispatcher operations.
// Use a pool timer scoped to DoDragDrop, not the UI thread or the transfer.
internal sealed class FileDragGuard : IDisposable
{
    readonly Timer timer;
    readonly object gate = new();
    readonly nint source;
    long? released;
    bool finished;

    internal FileDragGuard(nint source)
    {
        this.source = source;
        timer = new Timer(Check, null, 250, 250);
    }

    internal static bool Stale(ref long? released, bool down, long now)
    {
        if (down) { released = null; return false; }
        released ??= now;
        return now - released.Value >= 1500;
    }

    void Check(object? state)
    {
        lock (gate)
        {
            if (finished || !Stale(ref released, Shell.LeftDown, Environment.TickCount64)) return;
            finished = true;
            Desktop.CancelFileDrag(source);
        }
    }

    public void Dispose()
    {
        lock (gate) finished = true;
        timer.Dispose();
    }
}

static partial class Desktop
{
    internal static void CancelFileDrag(nint source)
    {
        // Only address our own initiating Files window. Never send global input.
        if (source == 0 || GetWindowThreadProcessId(source, out var pid) == 0 || pid != Environment.ProcessId) return;
        PostMessageW(source, 0x001F, 0, 0); // WM_CANCELMODE
        PostMessageW(source, 0x0100, 0x1B, 1); // WM_KEYDOWN, Escape
        PostMessageW(source, 0x0101, 0x1B, unchecked((int)0xC0000001));
    }
}
