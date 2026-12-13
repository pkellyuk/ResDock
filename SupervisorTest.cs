using System.Diagnostics;
using System.Threading.Channels;
using System.Windows;

namespace ResDock;

internal static partial class ComponentTest
{
    // Like --desktop-restore-test, run this only with the normal overlay closed.
    internal static int Supervisor()
    {
        var log = Path.Combine(Path.GetTempPath(), "ResDock-supervisor-test.txt");
        File.WriteAllText(log, "");
        var root = Directory.CreateTempSubdirectory("ResDock-supervisor-");
        var app = new Application();
        var dock = new DockWindow(new Pins(Path.Combine(root.FullName, "pins.txt")),
            new Preferences(Path.Combine(root.FullName, "settings.json")));
        var before = Desktop.IconView();
        bool visible = Shell.IsWindowVisible(before.Handle);
        void Check(bool pass, string label)
        {
            File.AppendAllText(log, $"{(pass ? "PASS" : "FAIL")} {label}\n");
            if (!pass) throw new IOException(label);
        }
        dock.ContentRendered += async (_, _) =>
        {
            try
            {
                using var supervisor = new Components(dock, 0, root.FullName);
                var ready = Channel.CreateUnbounded<(string role, int pid)>();
                supervisor.Ready += (role, pid) => ready.Writer.TryWrite((role, pid));
                async Task<Process> WaitReady(string role)
                {
                    using var ct = new CancellationTokenSource(12000);
                    var next = await ready.Reader.ReadAsync(ct.Token);
                    Check(next.role == role, $"{role} ready");
                    return Process.GetProcessById(next.pid);
                }
                var options = new DockOptions(DesktopOverlay: true, Theme: "Glass");
                supervisor.Apply(options, false);
                using var desktop = await WaitReady("desktop");
                Check(!Shell.IsWindowVisible(before.Handle), "overlay owns desktop suppression");
                supervisor.Browse("");
                using var files = await WaitReady("files");
                await Task.Delay(850);
                files.Refresh();
                Check(files.MainWindowHandle != 0, "file window visible");
                files.Kill();
                using var replacement = await WaitReady("files");
                Check(!desktop.HasExited && replacement.Id != files.Id, "Files restarts independently");
                desktop.Kill();
                using var surface = await WaitReady("desktop");
                Check(!replacement.HasExited && surface.Id != desktop.Id, "overlay restarts independently");
                supervisor.Preview(options with { GlassTransparency = 95 });
                await Task.Delay(500);
                supervisor.Apply(new(), false);
                await Task.WhenAll(surface.WaitForExitAsync(), replacement.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(8));
                Check(surface.ExitCode == 0 && replacement.ExitCode == 0, "both stop cleanly when disabled");
                await Task.Delay(1100);
                Check(!ready.Reader.TryRead(out _) && before == Desktop.IconView() &&
                    Shell.IsWindowVisible(before.Handle) == visible, $"no unwanted restart, Explorer icons restored to {visible}");
                dock.Close();
            }
            catch (Exception ex) { File.AppendAllText(log, ex.ToString()); app.Shutdown(25); }
        };
        try { return app.Run(dock); }
        finally { root.Delete(true); }
    }
}
