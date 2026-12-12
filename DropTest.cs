using System.Windows;
using System.Windows.Controls;

namespace ResDock;

static class DropTest
{
    static string EventName(Guid id) => @"Local\ResDockDropTest-" + id;
    public static int Signal(Guid id)
    {
        if (!EventWaitHandle.TryOpenExisting(EventName(id), out var target)) return 8;
        using (target) target.Set();
        return 0;
    }

    public static int Run()
    {
        var root = Directory.CreateTempSubdirectory("ResDock-test-").FullName;
        var log = Path.Combine(Path.GetTempPath(), "ResDock-drop-test.txt");
        File.WriteAllText(log, "");
        void Check(bool pass, string name)
        {
            File.AppendAllText(log, (pass ? "PASS " : "FAIL ") + name + Environment.NewLine);
            if (!pass) throw new InvalidOperationException(name);
        }

        var app = new Application();
        var store = new Pins(Path.Combine(root, "pins.txt"));
        string existing = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        File.WriteAllLines(Path.Combine(root, "pins.txt"), [existing]);
        var dock = new DockWindow(store, new Preferences(Path.Combine(root, "settings.json")));
        dock.ContentRendered += async (_, _) =>
        {
            try
            {
                for (int i = 0; i < 100 && dock.Latest == null; i++) await Task.Delay(50);
                Check(dock.AllowDrop && dock.Latest != null, "live drop surface");
                string folder = Directory.CreateDirectory(Path.Combine(root, "Folder A")).FullName;
                string document = Path.Combine(root, "Note α.txt");
                File.WriteAllText(document, "unchanged");
                var id = Guid.NewGuid();
                using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(id));
                string link = Path.Combine(root, "Example shortcut.lnk");
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                dynamic shortcut = shell.CreateShortcut(link);
                shortcut.TargetPath = Environment.ProcessPath!;
                shortcut.Arguments = "--pin-probe " + id;
                shortcut.WorkingDirectory = folder;
                shortcut.Save();
                byte[] original = File.ReadAllBytes(link);

                string exe = Environment.ProcessPath!;
                var data = new DataObject(DataFormats.FileDrop, new[] { link, document, folder, exe, existing, document.ToUpperInvariant(), folder + "\\", Path.Combine(root, "missing") });
                var batch = Pins.ReadDrop(data, store.Load());
                Check(batch.Added.Count == 4 && batch.Duplicates == 3 && batch.Skipped == 1, "mixed multi-drop counts");
                Check(dock.AcceptDrop(data, DragDropEffects.Move) == DragDropEffects.None, "reject move-only");
                Check(dock.AcceptDrop(new DataObject("text only"), DragDropEffects.Copy) == DragDropEffects.None, "reject text");
                Check(dock.AcceptDrop(data, DragDropEffects.Copy | DragDropEffects.Link | DragDropEffects.Move) == DragDropEffects.Link, "link effect");
                Check(dock.AcceptDrop(data, DragDropEffects.Copy) == DragDropEffects.None, "duplicate drop ignored");
                string[] expected = [existing, link, document, folder, exe];
                Check(new Pins(Path.Combine(root, "pins.txt")).Load().SequenceEqual(expected), "reload preserves old pin, order and unique paths");
                Check(dock.Apps.Children.Cast<Tile>().Take(expected.Length).Select(t => t.ItemPath).SequenceEqual(expected), "render pinned tiles");
                Check(expected.All(p => Desktop.Icon(p) != null), "shell icons");
                Check(!signal.WaitOne(0), "no launch on drop");
                var tile = dock.Apps.Children.Cast<Tile>().Single(t => t.ItemPath == link);
                tile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(await Task.Run(() => signal.WaitOne(5000)), "launch shortcut with arguments");
                Check(File.ReadAllBytes(link).SequenceEqual(original) && File.ReadAllText(document) == "unchanged" && Directory.Exists(folder), "originals unchanged");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                File.AppendAllText(log, ex.ToString());
                app.Shutdown(8);
            }
        };
        try { return app.Run(dock); }
        finally { Directory.Delete(root, true); }
    }
}

