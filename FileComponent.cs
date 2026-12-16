using System.Windows;
using System.Windows.Controls;

namespace ResDock;

internal sealed partial class FileSession
{
    DockOptions enabled = new();
    internal bool SpringFolders => enabled.SpringFolders;
    internal int SpringDelay => enabled.SpringDelay;
    Peer[] peers = [];
    readonly Dictionary<Guid, TaskCompletionSource<FileReply>> pending = [];

    readonly Dictionary<Guid, CancellationTokenSource> requests = [];
    string? testRoot;
    internal static int Run(string role, int owner, string channel, string? testRoot = null)
    {
        try
        {
            using var pipe = ComponentPipe.Connect(owner, channel);
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var session = new FileSession(role, pipe) { testRoot = testRoot };
            using var health = Health.Watch(role, app.Dispatcher);
            // The pipe is also a lifetime lease. Even a blocked OLE drag cannot
            // keep a desktop surface or LAN listener alive after dock exit.
            _ = Task.Run(() => pipe.Pump(0, m => app.Dispatcher.InvokeAsync(() => session.Receive(m)), () =>
            {
                app.Dispatcher.InvokeAsync(() => app.Shutdown());
                Thread.Sleep(4000);
                Environment.Exit(10);
            }));
            app.Exit += (_, _) => session.center?.Shutdown();
            return app.Run();
        }
        catch (Exception ex) { Health.Log(role, ex.GetType().Name); return 10; }
    }

    internal void StartRemoteDrag(Guid id, Peer source, string[] paths) =>
        pipe?.Send(new("drag", Source: source.Id, Paths: paths, Id: id));
    internal void EndRemoteDrag(Guid id) => pipe?.Send(new("endDrag", Id: id));
    internal void DropRemote(Guid id, Peer? target, string? path) =>
        pipe?.Send(new("drop", Path: path, Target: target?.Id, Id: id));

    internal void ShowSettings() => pipe?.Send(new("settings"));
    internal void ShowDockMenu(ContextMenu menu, string? title)
    {
        DockWindow.StyleMenu(menu, title);
        menu.StaysOpen = false;
        menu.Opened += (_, _) => MenuSession.Attach(menu);
        menu.IsOpen = true;
    }

    internal void UseLocalTestService(LanService service, string root)
    {
        if (role != "test" || service.Self.Address != "127.0.0.1") throw new InvalidOperationException();
        testRoot = root;
        sharing = service;
    }

    internal Peer? Resolve(string? id) => id == null ? null :
        Peers.FirstOrDefault(p => p.Id == id) ?? throw new IOException("This PC is no longer paired.");

    internal async Task<FileReply> Request(Peer? peer, FileRequest request, CancellationToken token = default)
    {
        if (peer == null || role is "test" or "transfer") return await Files.Request(peer, request, token);
        var id = Guid.NewGuid();
        var completion = pending[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            pipe!.Send(new("request", Source: peer.Id, Id: id, Request: request));
            var reply = await completion.Task.WaitAsync(TimeSpan.FromSeconds(95), token);
            if (reply.Error != null) throw new IOException(reply.Error);
            return reply;
        }
        finally
        {
            pending.Remove(id);
            if (!completion.Task.IsCompleted) pipe!.Send(new("cancel", Id: id));
        }
    }

    void Configure(DockOptions options, Peer[] devices)
    {
        enabled = options;
        if (!ZoomEnabled) ResetWorkspace();
        desktopIcon?.RefreshGrid();
        peers = devices;
        DockWindow.ApplyTheme(enabled);
        if (role == "transfer")
        {
            if (!enabled.LanSharing) StopSharing();
            else
            {
                sharing ??= new LanService(testRoot);
                if (testRoot == null) ClipboardSync ??= new ClipboardBridge(sharing);
            }
        }
        if (role == "desktop" && desktopIcon == null && enabled.DesktopOverlay)
        {
            desktopIcon = new ThisPcIcon(this);
            desktopIcon.Closed += (_, _) =>
            {
                iconGuard?.Dispose();
                iconGuard = null;
                if (!Dispatcher.HasShutdownStarted) Application.Current?.Shutdown();
            };
            desktopIcon.Show();
            StartMonitors();
            iconGuard = new TaskbarGuard(true);
        }
        RefreshDevices();
    }

    async void Receive(ComponentMessage m)
    {
        try
        {
            switch (m.Op)
            {
                case "configure":
                    Configure(m.Options!, m.Devices ?? []);
                    pipe!.Send(new("ready"));
                    break;
                case "theme": DockWindow.ApplyTheme(m.Options!); break;
                case "toggle-workspace" or "corner-fit" or "corner-zoom" when role == "desktop":
                    ToggleWorkspace(Desktop.GetForegroundWindow(), m.Op switch
                    {
                        "corner-fit" => CornerAction.FitWorkspace,
                        "corner-zoom" => CornerAction.ZoomOut,
                        _ => null
                    });
                    break;
                case "zoom-desktop" when role == "desktop": ShowWorkspace(); break;
                case "devices":
                    peers = m.Devices!;
                    RefreshDevices();
                    break;
                case "portal" when role == "desktop": AtPointer()?.AddPortal(m.Path!, Resolve(m.Source), query: m.Paths?.FirstOrDefault()); break;
                case "pin" when role == "desktop": AtPointer()?.Pin(m.Path!); break;
                case "restore" when role == "files":
                    if (WindowOverview.Saved().FirstOrDefault(l => l.Name == m.Path)?.Files is { } workspace)
                    {
                        Browse("");
                        browsers.Last().RestoreTabs(workspace);
                    }
                    break;
                case "browse" when role == "files": Browse(m.Path, Resolve(m.Source)); break;
                case "nearby" when role == "transfer": Nearby(m.Paths); break;
                case "shelf" when role == "transfer":
                    Nearby();
                    devices?.AddShelf(Resolve(m.Source), m.Paths!);
                    break;
                case "transfers" when role == "transfer": ShowTransfers(); break;
                case "copy" when role == "transfer":
                    CopyFiles(Resolve(m.Source), m.Paths!, Resolve(m.Target), m.Path, m.Id, m.Conflict, m.Move);
                    break;
                case "refresh-bin" when role == "files": RefreshBin(); break;
                case "refresh":
                    foreach (var board in Boards) board.RefreshPortals();
                    foreach (var b in browsers.ToArray()) b.Refresh();
                    break;
                case "request" when role == "transfer":
                    if (m.Source == null || m.Request?.Op is not ("list" or "folder-size" or "folder" or "rename" or "delete" or "read" or "info" or "search"))
                        throw new IOException("Invalid file operation.");
                    if (m.Request.Op == "read" && (m.Request.Size <= 0 || m.Request.Size > FileHost.Chunk))
                        throw new IOException("Preview exceeds the limit.");
                    using (var request = requests[m.Id] = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
                    {
                        try
                        {
                            var result = await Files.Request(Resolve(m.Source), m.Request, request.Token);
                            pipe!.Send(new("reply", Target: m.Target, Id: m.Id, Reply: result, Preview: result.Data));
                        }
                        finally { requests.Remove(m.Id); }
                    }
                    break;
                case "cancel" when role == "transfer":
                    if (requests.TryGetValue(m.Id, out var cancelled)) cancelled.Cancel();
                    break;
                case "reply":
                    if (pending.TryGetValue(m.Id, out var completion))
                    {
                        m.Reply!.Data = m.Preview;
                        completion.TrySetResult(m.Reply);
                    }
                    break;
                case "offline":
                    foreach (var job in pending.Values) job.TrySetException(new IOException("Transfer service stopped."));
                    break;
                case "test-throttle" when role == "transfer" && testRoot != null:
                    Center.Limit.SelectedIndex = 2;
                    break;
                case "test-resume" when role == "transfer" && testRoot != null:
                    var restored = Center.FindJob(m.Id);
                    if (restored.State != "Paused") throw new IOException("Expected a paused job.");
                    Center.Toggle(restored);
                    break;
                case "test-result" when role == "transfer" && testRoot != null:
                    var row = Center.FindJob(m.Id);
                    pipe!.Send(new("job-result", Id: m.Id, Path: row.Plan.Reused.ToString(), Error: row.Detail, Target: row.State));
                    break;
                case "test-tab" when role == "files" && testRoot != null:
                    browsers.Single().NewTab(m.Path, Resolve(m.Source));
                    break;
                case "test-save" when role == "files" && testRoot != null:
                    browsers.Single().SaveTabs();
                    pipe!.Send(new("saved"));
                    break;
                case "test-restore" when role == "files" && testRoot != null:
                    var window = browsers.Single();
                    window.RestoreTabs(Library.Saved ?? throw new IOException("Missing saved workspace."));
                    pipe!.Send(new("restored", Paths: window.Panes.Select(p => p.Folder ?? "").ToArray(),
                        Error: window.Unavailable.Visibility == Visibility.Visible ? window.UnavailableText.Text : null));
                    break;
                case "check-list" when role == "files" && testRoot != null:
                    var pane = browsers.Single().Active;
                    pipe!.Send(new("listing", Id: m.Id, Source: pane.Device?.Id, Path: pane.Folder,
                        Target: pane.Items.Items.Count.ToString(), Error: pane.Status.Text));
                    break;
                case "ping": pipe!.Send(new("pong", Id: m.Id, Path: browsers.Count.ToString())); break;
            }
        }
        catch (Exception ex)
        {
            if (m.Op == "request") pipe!.Send(new("reply", Target: m.Target, Id: m.Id, Reply: new(Error: ex.Message)));
            else
            {
                pipe!.Send(new("error", Error: ex.Message));
                if (m.Op == "configure" && role == "desktop") Application.Current.Shutdown(11);
            }
        }
    }
}
