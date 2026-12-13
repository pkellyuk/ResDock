using System.Windows;
using System.Windows.Interop;

namespace ResDock;

static partial class Desktop
{
    internal static (nint Handle, uint Pid) IconView()
    {
        GetWindowThreadProcessId(GetShellWindow(), out var explorer);
        nint view = 0;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != explorer) return true;
            var shell = Shell.FindWindowEx(h, 0, "SHELLDLL_DefView", null);
            if (shell != 0) view = Shell.FindWindowEx(shell, 0, "SysListView32", "FolderView");
            return view == 0;
        }, 0);
        return (view, explorer);
    }

    internal static void Lower(nint handle) => SetWindowPos(handle, 1, 0, 0, 0, 0, 0x13);
}

// Only restore the exact Explorer view we hid. Never toggle Explorer preferences.
internal sealed class DesktopIcons : IDisposable
{
    (nint Handle, uint Pid) hidden;
    internal void Hide()
    {
        var view = Desktop.IconView();
        if (view.Handle == 0 || !Shell.IsWindowVisible(view.Handle)) return;
        hidden = view;
        Desktop.SetBarVisible(view.Handle, false);
    }
    public void Dispose()
    {
        if (hidden.Handle != 0 && Desktop.IconView() == hidden)
            Desktop.SetBarVisible(hidden.Handle, true);
    }
}

public partial class DockWindow
{
    ThisPcIcon? desktopIcon;
    readonly List<FileView> browsers = [];
    internal void RefreshDevices()
    {
        desktopIcon?.UpdateDevices();
        foreach (var window in browsers.ToArray()) window.UpdatePlaces();
    }
    void CloseBrowsers()
    {
        foreach (var window in browsers.ToArray()) window.Close();
    }
    Transfers? transfers;
    internal Transfers Files => transfers ??= new Transfers(() => sharing);
    internal IEnumerable<Peer> Peers => sharing?.Paired ?? [];
    Window? progress;
    CancellationTokenSource? transferring;
    internal async void CopyFiles(Peer? source, string[] paths, Peer? destination, string? folder)
    {
        if (transferring != null) { MessageBox.Show("Wait for the current transfer to finish or cancel it.", "ResDock"); return; }
        var text = new System.Windows.Controls.TextBlock { Text = "Preparing…", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
        var cancel = new System.Windows.Controls.Button { Content = "Cancel", Margin = new Thickness(16), Padding = new Thickness(6) };
        progress?.Close();
        var window = progress = new Window { Title = "ResDock · Transfers", Width = 420, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new System.Windows.Controls.StackPanel { Children = { text, cancel } } };
        using var token = transferring = new CancellationTokenSource();
        bool active = true;
        cancel.Click += (_, _) => { if (active) token.Cancel(); else window.Close(); };
        window.Closed += (_, _) => { if (active) token.Cancel(); if (progress == window) progress = null; };
        window.Show();
        try
        {
            folder ??= (await Files.Request(destination, new("inbox", ""), token.Token)).Value!;
            foreach (var path in paths)
                await Files.Copy(source, path, destination, folder, s => Dispatcher.InvokeAsync(() => { if (active) text.Text = s; }), token.Token);
            text.Text = $"Copied {paths.Length} items to {destination?.Name ?? "this PC"} · {folder}";
        }
        catch (OperationCanceledException) { text.Text = "Transfer cancelled or timed out."; }
        catch (Exception ex) { text.Text = ex.Message; }
        finally
        {
            active = false;
            transferring = null;
            cancel.Content = "Done";
            foreach (var b in browsers) b.Refresh();
        }
    }
    TaskbarGuard? iconGuard;
    LanService? sharing;
    NearbyWindow? devices;

    void SetExtras(DockOptions value, bool show = true)
    {
        if (windowsPins == null) return;
        try
        {
            if (value.DesktopOverlay && desktopIcon == null)
            {
                var window = new ThisPcIcon(this);
                desktopIcon = window;
                window.Closed += (_, _) =>
                {
                    desktopIcon = null;
                    iconGuard?.Dispose();
                    iconGuard = null;
                };
                window.Show();
                try { iconGuard = new TaskbarGuard(true); }
                catch { window.Close(); throw; }
            }
            if (!value.DesktopOverlay) desktopIcon?.Close();
            if (!value.LanSharing) StopSharing();
            else if (sharing == null)
            {
                sharing = new LanService();
                if (show) Nearby();
            }
            if (!value.DesktopOverlay && !value.LanSharing) CloseBrowsers();
            RefreshDevices();
        }
        catch (Exception ex) { throw new IOException("Could not start the selected feature. " + ex.Message, ex); }
    }

    void StopSharing()
    {
        foreach (var b in browsers.Where(b => b.Remote).ToArray()) b.Close();
        devices?.Close();
        sharing?.Dispose();
        sharing = null;
    }

    void StopExtras()
    {
        progress?.Close();
        transfers?.Dispose();
        desktopIcon?.Close();
        CloseBrowsers();
        StopSharing();
    }

    internal void Browse(string? path, Peer? peer = null)
    {
        var browser = new FileView(this);
        browsers.Add(browser);
        browser.Closed += (_, _) => browsers.Remove(browser);
        if (browsers.Count > 1)
        {
            browser.WindowStartupLocation = WindowStartupLocation.Manual;
            var previous = browsers[^2];
            browser.Left = Math.Clamp(previous.Left + 40, 0, Math.Max(0, SystemParameters.WorkArea.Width - browser.Width));
            browser.Top = Math.Clamp(previous.Top + 40, 0, Math.Max(0, SystemParameters.WorkArea.Height - browser.Height));
        }
        browser.Show();
        browser.Navigate(path, peer);
        browser.WindowState = WindowState.Normal;
        browser.Activate();
    }

    internal bool HasDesktop => desktopIcon != null;
    internal void PinDesktop(string path) => desktopIcon?.Pin(path);
    internal bool CanShare => sharing != null;

    internal void Nearby(string[]? paths = null)
    {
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
