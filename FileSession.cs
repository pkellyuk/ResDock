using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ResDock;

internal sealed partial class FileSession(string role, ComponentPipe? pipe) : IDisposable
{
    readonly Dispatcher Dispatcher = Dispatcher.CurrentDispatcher;
    ThisPcIcon? desktopIcon;
    readonly List<FileWindow> browsers = [];
    internal void RefreshDevices()
    {
        if (role == "transfer") pipe!.Send(new("devices", Devices: Peers.ToArray()));
        desktopIcon?.UpdateDevices();
        foreach (var board in Boards) board.RefreshPortals();
        foreach (var window in browsers.ToArray()) window.UpdatePlaces();
    }
    void CloseBrowsers()
    {
        foreach (var window in browsers.ToArray()) window.Close();
    }
    Transfers? transfers;
    internal Transfers Files => transfers ??= new Transfers(() => sharing);
    internal IEnumerable<Peer> Peers => sharing?.Paired ?? peers;
    TransferCenter? center;
    internal void ShowTransfers()
    {
        if (role is "files" or "desktop") pipe!.Send(new("transfers"));
        else Center.Reveal();
    }
    TransferCenter Center => center ??= new(this, Path.Combine(testRoot ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResDock"), "jobs"));
    internal void TransferStatus(string op, Guid job)
    {
        pipe?.Send(new(op, Id: job));
        if (op == "refresh") foreach (var b in browsers.ToArray()) b.Refresh();
    }
    internal void CopyFiles(Peer? source, string[] paths, Peer? destination, string? folder, Guid job = default, Conflict conflict = Conflict.KeepBoth, bool move = false)
    {
        if (paths.Length == 0) return;
        if (job == Guid.Empty) job = Guid.NewGuid();
        if (role is "files" or "desktop")
        {
            pipe!.Send(new("copy", Path: folder, Source: source?.Id, Target: destination?.Id, Paths: paths, Id: job, Conflict: conflict, Move: move));
            return;
        }
        try
        {
            Center.Enqueue(new()
            {
                Id = job, From = source?.Id, To = destination?.Id, Paths = paths, Folder = folder, Conflict = conflict, Move = move,
                FromName = source?.Name ?? "This PC", ToName = destination?.Name ?? "This PC"
            });
        }
        catch (Exception ex)
        {
            if (testRoot != null) throw new IOException(ex.ToString());
            MessageBox.Show(ex.Message, "Cannot queue transfer");
        }
    }
    TaskbarGuard? iconGuard;
    LanService? sharing;
    NearbyWindow? devices;

    internal ClipboardBridge? ClipboardSync { get; private set; }
    internal void Collect(Peer? source, string[] paths) =>
        pipe?.Send(new("shelf", Source: source?.Id, Paths: paths));
    void StopSharing()
    {
        foreach (var b in browsers.Where(b => b.Remote).ToArray()) b.Close();
        devices?.Close();
        ClipboardSync?.Dispose();
        ClipboardSync = null;
        if (role != "test") sharing?.Dispose();
        sharing = null;
    }

    public void Dispose()
    {
        ResetWorkspace();
        SaveLibrary();
        center?.Shutdown();
        transfers?.Dispose();
        if (desktopIcon != null) StopMonitors();
        if (desktopIcon?.IsLoaded == true) desktopIcon.Close();
        iconGuard?.Dispose();
        iconGuard = null;
        CloseBrowsers();
        StopSharing();
    }

    internal void Browse(string? path, Peer? peer = null)
    {
        if (role is "desktop" or "transfer")
        {
            pipe!.Send(new("browse", Path: path, Source: peer?.Id));
            return;
        }
        var browser = new FileWindow(this);
        browsers.Add(browser);
        browser.Closed += (_, _) => browsers.Remove(browser);
        var key = FolderPlacement.Key(path, peer);
        bool duplicate = browsers.Any(b => b != browser && b.PositionKey == key);
        if ((duplicate || !browser.RestorePosition(key)) && browsers.Count > 1)
        {
            browser.WindowStartupLocation = WindowStartupLocation.Manual;
            var previous = browsers[^2];
            browser.Left = Math.Clamp(previous.Left + 40, 0, Math.Max(0, SystemParameters.WorkArea.Width - browser.Width));
            browser.Top = Math.Clamp(previous.Top + 40, 0, Math.Max(0, SystemParameters.WorkArea.Height - browser.Height));
        }
        browser.Show();
        browser.Navigate(path, peer);
        browser.BringFolderForward();
    }

    internal bool HasDesktop => enabled.DesktopOverlay;
    internal void PinPortal(string path, Peer? peer) => pipe?.Send(new("portal", Path: path, Source: peer?.Id));
    internal void PinDesktop(string path) => pipe?.Send(new("pin", Path: path));
    internal bool CanShare => enabled.LanSharing || sharing != null;

    internal void Nearby(string[]? paths = null)
    {
        if (role is "desktop" or "files") { pipe!.Send(new("nearby", Paths: paths)); return; }
        if (sharing == null) return;
        if (devices == null)
        {
            devices = new NearbyWindow(this, sharing);
            devices.Closed += (_, _) => devices = null;
            devices.Show();
        }
        if (paths != null) devices.SelectFiles(paths);
        devices.WindowState = WindowState.Normal;
        devices.Activate();
    }
}
