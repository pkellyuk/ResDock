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
                dock.UpdateLayout();
                var first = (Tile)dock.Apps.Children[0];
                var third = (Tile)dock.Apps.Children[2];
                dock.Strip.ScrollToLeftEnd();
                dock.UpdateLayout();
                Check(tile.CaptureMouse() && dock.BeginDrag(tile), "transfer capture for icon drag");
                var ghost = (System.Windows.Media.Imaging.BitmapSource)dock.DragLayer.Children.OfType<Image>().Single().Source;
                var pixels = new int[ghost.PixelWidth * ghost.PixelHeight];
                ghost.CopyPixels(pixels, ghost.PixelWidth * 4, 0);
                Check(pixels.Any(p => p != 0), "drag preview contains icon pixels");
                Check(dock.Destination(new Point(4, 25)) == (first, -1) &&
                    dock.Destination(new Point(28, 25)) == (first, 0) &&
                    dock.Destination(new Point(51, 25)) == (first, 1) &&
                    dock.Destination(new Point(28, -10)).target == null, "left, group, right and cancel zones");
                dock.Apps.ReleaseMouseCapture();
                Check(dock.DragLayer.Children.Count == 0, "capture loss clears preview");
                dock.Move(tile, first, -1);
                Check(store.Load()[0] == link, "move left");
                dock.Move(tile, first, 1);
                Check(store.Load().SequenceEqual(expected), "move right");
                var stopped = new Snapshot([], new(), 1024);
                var running = new Snapshot([], new() { [existing] = new Usage(25, 256, 1) }, 1024);
                var normal = (StackPanel)((Grid)first.Content).Children[0];
                var bars = (StackPanel)normal.Children[1];
                first.UpdateMeters(stopped);
                Check(bars.Visibility == Visibility.Hidden, "stopped dock app hides both tracks");
                first.UpdateMeters(running);
                Check(bars.Visibility == Visibility.Visible, "background process shows dock bars");
                Check(new Sampler().Read([link]).Stats.ContainsKey(link), "shortcut meters resolve executable with arguments");
                dock.Move(tile, first, 0);
                dock.Move(third, first, 0);
                Check(first.Members.Length == 3 && !dock.Apps.Children.Contains(tile) &&
                    new PinOverlay(store).Groups.Single().SequenceEqual(expected.Take(3)), "group, extend and reload");
                dock.Move(first, (Tile)dock.Apps.Children[1], 1);
                Check(store.Load()[0] == folder, "move group as a unit");
                dock.Separate(first, third);
                Check(first.Members.Length == 2 && dock.Apps.Children.Contains(third), "move member out");
                dock.UpdateLayout();
                dock.Configure(new DockOptions(StayOnTop: false));
                Check(!dock.Topmost, "normal stacking before group");
                var popup = dock.OpenGroup(first);
                dock.ApplyDodge(Environment.TickCount64, true, false, false);
                Check(dock.Topmost && popup.Topmost && dock.Opacity == 1, "group holds dock in front");
                var grid = popup.Icons;
                Check(popup.IsVisible && grid.Children.Count == 2, "group popup");
                popup.UpdateLayout();
                var small = (System.Windows.Controls.Primitives.UniformGrid)((Border)first.Content).Child;
                var miniBars = (StackPanel)((StackPanel)small.Children[0]).Children[1];
                var popupBars = (StackPanel)((StackPanel)((Button)grid.Children[0]).Content).Children[1];
                first.UpdateMeters(running);
                popup.UpdateLayout();
                Check(new[] { miniBars, popupBars }.All(panel => panel.IsVisible &&
                    panel.Children.Cast<Border>().All(track => ((Border)track.Child).Width == 17)), "group preview and open group match CPU and RAM");
                first.UpdateMeters(stopped);
                Check(!miniBars.IsVisible && !popupBars.IsVisible, "stopped group app hides both tracks");
                first.UpdateMeters(dock.Latest!);
                double left = grid.TranslatePoint(new Point(), popup).X;
                Check(Math.Abs(left - (popup.ActualWidth - grid.ActualWidth - left)) < 2, "balanced group margins");
                popup.Heading.Focus();
                popup.Heading.Text = "Work";
                grid.Focus();
                Check(new PinOverlay(store).GroupName(link) == "Work" && first.GroupName == "Work", "save group name");
                var workspace = new PinOverlay(store);
                var savedGroups = workspace.Capture();
                workspace.RestoreGroups(savedGroups with { Groups = [] });
                Check(workspace.Groups.Length == 0, "alternate workspace ungroups existing pins");
                workspace.RestoreGroups(savedGroups);
                Check(new PinOverlay(store).GroupName(link) == "Work", "workspace restores named groups");
                var memberButton = (Button)grid.Children[1];
                Check(memberButton.CaptureMouse() && dock.StartMemberDrag(popup, memberButton, tile, first, _ => { }),
                    "member drag captures across popup and dock");
                Check(grid.IsMouseCaptured && dock.MemberDestination(popup, first,
                    memberButton.PointToScreen(new Point(40, 32))).index == 1, "hit second member during captured drag");
                Check(dock.MemberDestination(popup, first, first.PointToScreen(new Point(4, 32))) == (-1, first, -1),
                    "hit dock insertion slot from popup across windows");
                grid.ReleaseMouseCapture();
                Check(memberButton.Opacity == 1 && popup.IsVisible && !signal.WaitOne(0), "cancel member drag without launching");
                var corner = popup.PointToScreen(new Point());
                popup.OnLeftDown((int)corner.X + 30, (int)corner.Y + 30);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                Check(popup.IsVisible, "inside click keeps group open");
                popup.OnLeftDown((int)corner.X - 30, (int)corner.Y - 30);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                Check(!popup.IsVisible, "outside desktop click closes group");
                Check(!dock.Topmost, "restore normal stacking after group");
                dock.Configure(new DockOptions(StayOnTop: true));
                dock.UpdateGroupHover(0, first, false);
                dock.UpdateGroupHover(150, first, false);
                Check(!app.Windows.OfType<GroupPopup>().Any(), "passing over group does not open it");
                dock.UpdateGroupHover(250, first, false);
                var preview = app.Windows.OfType<GroupPopup>().Single();
                Check(preview.IsVisible && !preview.ShowActivated, "hover opens without requesting focus");
                dock.UpdateGroupHover(300, null, false);
                dock.UpdateGroupHover(450, null, true);
                dock.UpdateGroupHover(900, null, true);
                Check(preview.IsVisible, "cross gap and stay inside preview");
                dock.UpdateGroupHover(950, null, false);
                dock.UpdateGroupHover(1300, null, false);
                Check(!preview.IsVisible, "leaving closes hover preview");
                dock.Configure(new DockOptions(HoverGroups: false));
                dock.UpdateGroupHover(1400, first, false);
                dock.UpdateGroupHover(1800, first, false);
                Check(!app.Windows.OfType<GroupPopup>().Any(), "disabled hover stays closed");
                popup = dock.OpenGroup(first);
                grid = popup.Icons;
                Check(popup.Heading.Text == "Work", "reopen named group");
                ((Button)grid.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!popup.IsVisible, "selection closes group");
                Check(dock.Topmost, "preserve always-on-top after group");
                Check(dock.ReorderMember(first, 1, 0) == tile &&
                    new PinOverlay(store).Groups.Single().SequenceEqual([link, existing]) &&
                    tile.GroupName == "Work", "reorder first member and retain name on disk");
                Check(dock.ReorderMember(tile, 0, 1) == first, "reorder member to end");
                var folderTile = dock.Apps.Children.Cast<Tile>().Single(t => t.ItemPath == folder);
                dock.Move(third, folderTile, 0);
                var other = dock.OpenGroup(folderTile);
                other.Heading.Focus();
                other.Heading.Text = "Other";
                other.Icons.Focus();
                dock.UpdateLayout();
                Check(dock.MemberDestination(other, folderTile, first.PointToScreen(new Point(28, 32))) ==
                    (-1, first, 0), "hit another group center");
                other.Close();
                dock.TransferMember(first, tile, folderTile, 0);
                Check(first.Members.Length == 1 && folderTile.Members.SequenceEqual([folderTile, third, tile]) &&
                    new PinOverlay(store).GroupName(link) == "Other", "transfer to another group and dissolve singleton");
                dock.TransferMember(folderTile, folderTile, first, -1);
                Check(third.GroupName == "Other" && third.Members.SequenceEqual([third, tile]) &&
                    store.Load().IndexOf(folder) + 1 == store.Load().IndexOf(existing),
                    "drag first member to dock at chosen position");
                dock.Separate(third, null);
                dock.UpdateLayout();
                string added = Path.Combine(root, "new.txt"), extra = Path.Combine(root, "extra.txt");
                File.WriteAllText(added, "");
                File.WriteAllText(extra, "");
                DataObject Files(params string[] paths) => new(DataFormats.FileDrop, paths);
                dock.Strip.ScrollToLeftEnd();
                dock.UpdateLayout();
                Check(dock.AcceptDrop(Files(added), DragDropEffects.Link, 2) == DragDropEffects.Link &&
                    store.Load()[0] == added, "desktop insert at start");
                dock.UpdateLayout();
                Check(dock.AcceptDrop(Files(extra), DragDropEffects.Link, 55) == DragDropEffects.Link &&
                    store.Load().Take(2).SequenceEqual([added, extra]) && ((Tile)dock.Apps.Children[1]).ItemPath == extra,
                    "desktop insert between icons persists");
                Check(new PinOverlay(store).Groups.Length == 0 && dock.Apps.Children.Contains(tile), "ungroup");
                dock.Move((Tile)dock.Apps.Children[1], (Tile)dock.Apps.Children[0], 0);
                dock.UpdateLayout();
                var newGroup = (Tile)dock.Apps.Children[0];
                dock.TrackPinGroup(newGroup, 0);
                dock.TrackPinGroup(newGroup, 2000);
                Check(!app.Windows.OfType<GroupPopup>().Any(), "drag hover respects disabled group hover");
                dock.Configure(new DockOptions(SpringDelay: 600));
                dock.TrackPinGroup(newGroup, 3000);
                dock.TrackPinGroup(newGroup, 3500);
                Check(!app.Windows.OfType<GroupPopup>().Any(), "pin drag waits for the configured spring delay");
                dock.TrackPinGroup(newGroup, 3600);
                Check(app.Windows.OfType<GroupPopup>().Single().AllowDrop, "spring group accepts desktop drops");
                dock.EndPinHover();
                Check(!app.Windows.OfType<GroupPopup>().Any() && newGroup.Members.Length == 2, "cancel spring group keeps original members");
                var external = Path.Combine(root, "external.txt");
                File.WriteAllText(external, "source");
                Check(dock.AcceptDrop(Files(external), DragDropEffects.Link, group: newGroup) == DragDropEffects.Link &&
                    new PinOverlay(store).Groups.Any(g => g.Length == 3 && g.Last() == external) &&
                    File.ReadAllText(external) == "source", "pin inside open group preserves original file");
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

