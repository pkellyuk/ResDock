using System.Diagnostics;
using System.Windows.Threading;

namespace ResDock;

internal static class Health
{
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResDock");
    static readonly string Marker = Path.Combine(Root, "starting");

    internal static bool SafeStart()
    {
        try
        {
            Directory.CreateDirectory(Root);
            int attempts = 0;
            if (File.Exists(Marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(Marker) < TimeSpan.FromMinutes(2))
                int.TryParse(File.ReadAllText(Marker), out attempts);
            File.WriteAllText(Marker, (attempts + 1).ToString());
            _ = Task.Delay(30000).ContinueWith(_ => Started());
            return attempts >= 2;
        }
        catch { return false; }
    }

    internal static void Started()
    {
        try { File.Delete(Marker); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    internal static void Log(string role, string status)
    {
        try
        {
            Directory.CreateDirectory(Root);
            string file = Path.Combine(Root, role + "-health.log");
            if (File.Exists(file) && new FileInfo(file).Length > 128000) File.Move(file, file + ".old", true);
            File.AppendAllText(file, $"{DateTime.UtcNow:O} {Environment.ProcessId} {status}\n");
        }
        catch { /* Diagnostics must never prevent recovery. */ }
    }

    internal static Timer Watch(string role, Dispatcher dispatcher)
    {
        int waiting = 0;
        dispatcher.InvokeAsync(() =>
        {
            using var process = Process.GetCurrentProcess();
            Log(role, $"dispatcher ready {(DateTime.Now - process.StartTime).TotalMilliseconds:F0}ms");
        });
        _ = Task.Run(async () =>
        {
            await Task.Delay(10000);
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            await Task.Delay(10000);
            process.Refresh();
            Log(role, $"10s CPU {(process.TotalProcessorTime - cpu).TotalMilliseconds:F0}ms, working set {process.WorkingSet64 / 1048576} MiB");
        });
        return new Timer(_ =>
        {
            if (Interlocked.Increment(ref waiting) == 1)
                dispatcher.InvokeAsync(() => Interlocked.Exchange(ref waiting, 0), DispatcherPriority.Input);
            else if (waiting == 3) Log(role, "UI stalled");
        }, null, 2000, 2000);
    }
}
