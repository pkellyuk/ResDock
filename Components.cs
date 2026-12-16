using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace ResDock;

public partial class DockWindow
{
    Components? components;
    void SetExtras(DockOptions value, bool show = true)
    {
        if (windowsPins == null) return;
        components ??= new Components(this, dockHandle);
        components.Apply(value, show);
        SetMiddleOverview(value.MiddleOverview);
    }

    Task StopExtras()
    {
        SetMiddleOverview(false);
        overview?.Close();
        widgets?.Close();
        hoverView?.Close();
        search?.Close();
        Index.Dispose();
        var services = components;
        components = null;
        services?.Dispose();
        return services?.Stopped ?? Task.CompletedTask;
    }
}

internal sealed partial class Components : IDisposable
{
    sealed record Child(ComponentPipe Pipe, Process Process);
    readonly Dictionary<string, Child> children = [];
    readonly Dictionary<string, long> failures = [];
    readonly HashSet<string> restarting = [];
    readonly List<Task> stopping = [];
    internal Task Stopped => Task.WhenAll(stopping);
    readonly DockWindow dock;
    readonly nint handle;
    readonly string? testRoot;
    bool shortcut;
    Peer[] devices = [];
    readonly RemoteDrag drag = new();
    internal DockOptions Enabled { get; private set; } = new();
    bool active => Enabled.DesktopOverlay || Enabled.LanSharing;
    bool disposed;
    Guid copying;

    const int RecoveryKey = 0x5246;
    [DllImport("user32")] static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint hwnd, int id);

    internal Components(DockWindow dock, nint handle, string? testRoot = null)
    {
        this.testRoot = testRoot;
        this.dock = dock;
        this.handle = handle;
        if (handle != 0) HwndSource.FromHwnd(handle)?.AddHook(Recovery);
    }

    nint Recovery(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x312 && wParam == SearchKey) { handled = true; dock.SearchDesktop(); }
        if (message == 0x312 && wParam == RecoveryKey)
        {
            handled = true;
            if (children.ContainsKey("files")) Restart("files");
            if (Enabled.DesktopOverlay) Restart("desktop");
            if (!active) dock.ShowSettings();
        }
        return 0;
    }

    internal void ToggleWorkspace(CornerAction? corner) => Send("desktop", new(corner switch
    {
        CornerAction.FitWorkspace => "corner-fit",
        CornerAction.ZoomOut => "corner-zoom",
        _ => "toggle-workspace"
    }));

    internal void AddCommands(ContextMenu menu)
    {
        DockWindow.Add(menu, "Universal search" + (registered != null ? "    " + registered : ""), dock.SearchDesktop);
        if (!active) return;
        if (Enabled.DesktopOverlay && Enabled.ZoomDesktop)
            DockWindow.Add(menu, "16K workspace", () => Send("desktop", new("zoom-desktop")));
        DockWindow.Add(menu, "Transfer centre", () => Send("transfer", new("transfers")));
        DockWindow.Add(menu, "Browse files", () => Browse(null));
        if (Enabled.LanSharing) DockWindow.Add(menu, "Nearby devices", () => Send("transfer", new("nearby")));
        if (children.ContainsKey("files")) DockWindow.Add(menu, "Restart Files", () => Restart("files"));
        if (Enabled.DesktopOverlay) DockWindow.Add(menu, "Restart desktop", () => Restart("desktop"));
    }

    ComponentMessage Configuration => new("configure", Options: Enabled, Devices: devices);
    internal void Apply(DockOptions options, bool show)
    {
        bool startSharing = options.LanSharing && !Enabled.LanSharing;
        Enabled = options;
        ConfigureSearch(options.SearchShortcut);
        dock.Index.Enable(options.IndexFiles, options.IndexContent);
        if (handle != 0 && active && !shortcut)
            shortcut = RegisterHotKey(handle, RecoveryKey, 0x4007, 'R'); // Ctrl+Alt+Shift+R
        if (!active && shortcut)
        {
            UnregisterHotKey(handle, RecoveryKey);
            shortcut = false;
        }
        if (!options.LanSharing) { devices = []; drag.Clear(); PeersChanged?.Invoke(); }
        if (!options.DesktopOverlay) _ = Stop("desktop");
        if (!active)
        {
            _ = Stop("files");
            _ = Stop("transfer");
            return;
        }
        foreach (var child in children.Values) child.Pipe.Send(Configuration);
        if (options.LanSharing) Ensure("transfer");
        if (options.DesktopOverlay) Ensure("desktop");
        if (show && startSharing) Send("transfer", new("nearby"));
    }

    internal void Preview(DockOptions options)
    {
        foreach (var child in children.Values) child.Pipe.Send(new("theme", Options: options));
    }

    bool Allowed(string role) => !disposed && (role == "desktop" ? Enabled.DesktopOverlay : active);
    internal void OpenLayout(string name) => Send("files", new("restore", Path: name));
    internal void Browse(string? path) => Send("files", new("browse", Path: path));

    void Send(string role, ComponentMessage message)
    {
        if (!Allowed(role)) return;
        try
        {
            var child = Ensure(role) ?? throw new IOException($"ResDock {role} is restarting. Please try again shortly.");
            child.Pipe.Send(message);
        }
        catch (Exception ex)
        {
            if (message.Op == "request")
                children.GetValueOrDefault(message.Target ?? "files")?.Pipe.Send(new("reply", Id: message.Id, Reply: new(Error: ex.Message)));
            else MessageBox.Show(ex.Message, "ResDock");
        }
    }

    Child? Ensure(string role)
    {
        if (children.TryGetValue(role, out var current)) return current;
        if (!Allowed(role) || restarting.Contains(role)) return null;
        var (pipe, process) = ComponentPipe.Launch(role, testRoot);
        var child = children[role] = new Child(pipe, process);
        pipe.Send(Configuration);
        _ = Task.Run(() => pipe.Pump(process.Id, message =>
            dock.Dispatcher.InvokeAsync(() =>
            {
                if (children.GetValueOrDefault(role) == child) Route(role, message);
            }), () => dock.Dispatcher.InvokeAsync(() => Lost(role, child))));
        return child;
    }

    internal event Action<string, int>? Ready;
    void Route(string role, ComponentMessage m)
    {
        switch (m.Op)
        {
            case "ready": Ready?.Invoke(role, children[role].Process.Id); break;
            case "devices" when role == "transfer" && Enabled.LanSharing:
                devices = m.Devices!;
                PeersChanged?.Invoke();
                children.GetValueOrDefault("desktop")?.Pipe.Send(m);
                children.GetValueOrDefault("files")?.Pipe.Send(m);
                break;
            case "copying" when role == "transfer": copying = m.Id; break;
            case "reply" when role == "transfer" && m.Target == "search":
                if (searches.TryGetValue(m.Id, out var result))
                {
                    if (m.Reply?.Items is { } items) result.TrySetResult(items);
                    else result.TrySetException(new IOException(m.Reply?.Error ?? "Peer search unavailable."));
                }
                break;
            case "reply" when role == "transfer":
                children.GetValueOrDefault(m.Target == "desktop" ? "desktop" : "files")?.Pipe.Send(m);
                break;
            case "refresh" when role == "transfer":
                children.GetValueOrDefault("desktop")?.Pipe.Send(m);
                if (m.Op == "refresh" && copying == m.Id) copying = Guid.Empty;
                children.GetValueOrDefault("files")?.Pipe.Send(m);
                break;
            case "drag" when role is "files" or "desktop" && Enabled.LanSharing: drag.Begin(m); break;
            case "endDrag" when role is "files" or "desktop": drag.End(m.Id); break;
            case "drop" when role is "files" or "desktop" && Enabled.LanSharing:
                if (drag.Take(m) is { } copy) Send("transfer", copy);
                break;
            case "cancel" when role is "files" or "desktop": children.GetValueOrDefault("transfer")?.Pipe.Send(m); break;
            case "request" when role is "files" or "desktop": Send("transfer", m with { Target = role }); break;
            case "transfers" or "copy": Send("transfer", m); break;
            case "nearby" or "shelf" when Enabled.LanSharing: Send("transfer", m); break;
            case "pin" or "portal" when Enabled.DesktopOverlay: Send("desktop", m); break;
            case "refresh-bin" when role == "desktop": children.GetValueOrDefault("files")?.Pipe.Send(m); break;
            case "browse": Send("files", m); break;
            case "settings": dock.ShowSettings(); break;
            case "error": MessageBox.Show(m.Error, "ResDock · " + role); break;
        }
    }

    void Lost(string role, Child child)
    {
        if (children.GetValueOrDefault(role) != child) return;
        Health.Log(role, "disconnected");
        if (role == "transfer")
        {
            devices = [];
            foreach (var result in searches.Values) result.TrySetException(new IOException("Transfer service stopped."));
            PeersChanged?.Invoke();
            foreach (string target in new[] { "files", "desktop" })
            {
                var pipe = children.GetValueOrDefault(target)?.Pipe;
                pipe?.Send(new("offline"));
                pipe?.Send(new("devices", Devices: devices));
            }
        }
        long now = Environment.TickCount64;
        bool repeat = failures.TryGetValue(role, out long previous) && now - previous < 60000;
        failures[role] = now;
        bool interrupted = role == "transfer" && copying != Guid.Empty;
        if (!repeat) Restart(role);
        else
        {
            _ = Stop(role);
            MessageBox.Show($"ResDock {role} stopped twice in a minute. Automatic restarts are paused. Save settings to retry.", "ResDock");
        }
        if (interrupted) MessageBox.Show("The transfer service stopped during a copy. Check the destination and retry any missing files.", "ResDock");
    }

    async void Restart(string role)
    {
        if (!Allowed(role) || !restarting.Add(role)) return;
        try
        {
            await Stop(role);
            if (role == "desktop") await Task.Delay(700); // Give the old Explorer guard time to restore.
            restarting.Remove(role);
            if (!Allowed(role)) return;
            var next = Ensure(role);
            if (role == "files") next?.Pipe.Send(new("browse", Path: ""));
            Health.Log(role, "restarted");
        }
        catch (Exception ex) { if (!disposed) MessageBox.Show(ex.Message, "ResDock"); }
        finally { restarting.Remove(role); }
    }

    Task Stop(string role)
    {
        if (!children.Remove(role, out var child)) return Task.CompletedTask;
        if (role is "files" or "desktop") drag.Clear();
        if (role == "transfer") copying = Guid.Empty;
        stopping.RemoveAll(task => task.IsCompleted);
        var stop = StopChild(role, child);
        stopping.Add(stop);
        return stop;
    }

    // Pipe cancellation and the timeout must still run when the dispatcher exits.
    static async Task StopChild(string role, Child child)
    {
        using var process = child.Process;
        try
        {
            await Task.WhenAll(Task.Run(child.Pipe.Dispose), process.WaitForExitAsync())
                .WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Only the process launched and held by this supervisor.
            try
            {
                if (!process.HasExited) process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch (Exception ex) { Health.Log(role, ex.GetType().Name); }
        }
        catch (Exception ex) { Health.Log(role, ex.GetType().Name); }
    }

    public void Dispose()
    {
        disposed = true;
        ConfigureSearch("Off");
        if (shortcut) UnregisterHotKey(handle, RecoveryKey);
        foreach (var role in children.Keys.ToArray()) _ = Stop(role);
    }
}
