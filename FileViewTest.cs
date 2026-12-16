using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ResDock;

internal static class FileViewTest
{
    [DllImport("user32")] static extern nint WindowFromPoint(long point);
    [DllImport("user32")] static extern nint GetAncestor(nint window, uint flag);
    [DllImport("user32")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32")] static extern nint GetWindow(nint hwnd, uint command);

    static byte[] TestPdf()
    {
        string pdf = "%PDF-1.4\n";
        string offsets = "0000000000 65535 f \n";
        string[] objects = ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << >> >>"];
        for (int i = 0; i < objects.Length; i++)
        {
            offsets += $"{pdf.Length:D10} 00000 n \n";
            pdf += $"{i+1} 0 obj\n{objects[i]}\nendobj\n";
        }
        return System.Text.Encoding.ASCII.GetBytes(pdf + $"xref\n0 4\n{offsets}trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{pdf.Length}\n%%EOF\n");
    }

    static bool BrowserAboveDesktop(FileWindow browser, nint overlay)
    {
        // Another application can cover the test window. Verify their relative
        // order as well as making sure no click lands on the tested overlay.
        var p = browser.PointToScreen(new Point(250, 200));
        long packed = ((long)(int)p.Y << 32) | (uint)(int)p.X;
        if (GetAncestor(WindowFromPoint(packed), 2) == overlay) return false;
        var browserHandle = new WindowInteropHelper(browser).Handle;
        for (var h = GetWindow(overlay, 3); h != 0; h = GetWindow(h, 3)) // GW_HWNDPREV
            if (h == browserHandle) return true;
        return false;
    }

    // Opt-in because this check opens the real Windows Start menu.
    internal static int StartMenu()
    {
        var log = Path.Combine(Path.GetTempPath(), "ResDock-start-test.txt");
        var app = new Application();
        using var session = new FileSession("test", null);
        var root = Directory.CreateTempSubdirectory("ResDock-start-");
        var panel = new ThisPcIcon(session, Path.Combine(root.FullName, "desktop.json"));
        panel.ContentRendered += async (_, _) =>
        {
            try
            {
                if (Desktop.Panel() == null && !Shell.Shortcut()) throw new IOException("Release modifier keys before testing.");
                for (int i = 0; i < 60 && Desktop.Panel() == null; i++) await Task.Delay(50);
                await Task.Delay(350);
                if (Desktop.Panel() == null) throw new IOException("Start did not open.");
                void Click()
                {
                    panel.Board.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                        { RoutedEvent = Mouse.PreviewMouseDownEvent });
                    panel.Board.ReleaseMouseCapture();
                }
                Click();
                for (int i = 0; i < 40 && Desktop.Panel() != null; i++) await Task.Delay(50);
                if (Desktop.Panel() != null) throw new IOException("Start remained open.");
                Click();
                await Task.Delay(450);
                if (Desktop.Panel() != null || panel.IsActive) throw new IOException("Repeat click opened Start or activated the overlay.");
                File.WriteAllText(log, "PASS desktop click dismisses Start and a second click leaves it closed");
                app.Shutdown();
            }
            catch (Exception ex) { File.WriteAllText(log, ex.ToString()); app.Shutdown(30); }
        };
        try { return app.Run(panel); }
        finally { root.Delete(true); }
    }

    internal static int Restore()
    {
        var log = Path.Combine(Path.GetTempPath(), "ResDock-desktop-restore.txt");
        var before = Desktop.IconView();
        if (before.Handle == 0) return 23;
        bool visible = Shell.IsWindowVisible(before.Handle);
        try
        {
            using (var helper = new TaskbarGuard(true))
            {
                Thread.Sleep(350);
                if (Shell.IsWindowVisible(before.Handle)) throw new IOException("Icon view still visible");
            }
            Thread.Sleep(350);
            if (Desktop.IconView() != before || Shell.IsWindowVisible(before.Handle) != visible)
                throw new IOException("View did not return to its initial state.");
            File.WriteAllText(log, $"PASS same Explorer view restored, initial visibility {visible}");
            return 0;
        }
        catch (Exception e) { File.WriteAllText(log, e.Message); return 23; }
        finally
        {
            if (visible && Desktop.IconView() == before && !Shell.IsWindowVisible(before.Handle))
                Desktop.SetBarVisible(before.Handle, true);
        }
    }
    static async Task CheckLiveSearch(DirectoryInfo root, DockWindow dock, Action<bool, string> check)
    {
        var origin = root.CreateSubdirectory("live-origin").FullName;
        var target = root.CreateSubdirectory("live-peer").FullName;
        using var server = new LanService(target);
        Peer client;
        using (var local = new LanService(origin))
        {
            client = local.Self;
            local.Pair(server.Self with { Name = "TestPC" }, true);
            server.Pair(client, true);
        }
        string source = Path.Combine(target, "Live-note.txt");
        File.WriteAllText(source, "hello");
        using var services = new Components(dock, 0, origin);
        int pid = 0;
        services.Ready += (role, id) => { if (role == "transfer") pid = id; };
        services.Apply(new DockOptions(LanSharing: true, SearchShortcut: "Off"), false);
        for (int i = 0; i < 160 && pid == 0; i++) await Task.Delay(50);
        check(pid > 0, "isolated search worker ready");
        using var process = System.Diagnostics.Process.GetProcessById(pid);
        var palette = new SearchWindow(dock, services);
        palette.Show();
        palette.Input.Text = "pc:TestPC Live";
        async Task WaitFor(Func<bool> condition, string label)
        {
            for (int i = 0; i < 120 && !condition(); i++) await Task.Delay(50);
            check(condition(), label);
        }
        await WaitFor(() => palette.Results.Items.Count == 1, "live search returns paired file");
        File.Move(source, Path.Combine(target, "Live-renamed.txt"));
        await Task.Delay(100);
        palette.RefreshLive(Environment.TickCount64 + 20000);
        await WaitFor(() => palette.Results.SelectedItem is SearchResult { Name: "Live-renamed.txt" },
            "paired query refresh replaces renamed result");
        await Task.Delay(100);
        palette.RefreshLive(Environment.TickCount64 + 40000);
        server.Pair(client, false);
        await WaitFor(() => palette.Results.Items.Count == 0 && palette.Status.Text.Contains("unavailable"),
            "revocation during live query clears stale results");
        palette.Input.Text = "31+7";
        check(palette.Results.Items.OfType<SearchResult>().Any(item => item.Name == "38"), "local calculator available after pairing loss");
        palette.Close();
        services.Apply(new DockOptions(SearchShortcut: "Off"), false);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
    }

    static void CheckSelection(FileList list, string mode, Action<bool,string> check)
    {
        list.UpdateLayout();
        Rect Bounds(int i)
        {
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(i);
            return new Rect(item.TranslatePoint(default, list), item.RenderSize);
        }
        var folder = Bounds(1);
        var file = Bounds(2);
        var both = Rect.Union(folder, file);
        both.Inflate(-3, -3);
        list.SelectBox(both, []);
        check(list.SelectionMode == SelectionMode.Extended && list.SelectedPaths.Length == 2 &&
            list.SelectedItems.Cast<FileView.Row>().Any(r => r.File.Folder) &&
            list.SelectedItems.Cast<FileView.Row>().Any(r => !r.File.Folder), mode + " selects a folder and file together");
        file.Inflate(-3, -3);
        list.SelectBox(file, []);
        check(list.SelectedItems.Count == 1 && list.SelectedItem == list.Items[2], mode + " shrinks selection");
        list.SelectBox(file, [(FileView.Row)list.Items[0]]);
        check(list.SelectedItems.Count == 2 && list.SelectedItems.Contains(list.Items[0]), mode + " additive selection");
        if (mode == "Icons")
        {
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(2);
            bool MouseEvent(UIElement target, RoutedEvent kind)
            {
                var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = kind };
                target.RaiseEvent(e);
                return e.Handled;
            }
            check(MouseEvent(item, Mouse.PreviewMouseDownEvent) && list.SelectedPaths.Length == 2, "pressing a selected file preserves the group for dragging");
            MouseEvent(list, Mouse.PreviewMouseUpEvent);
            check(!list.IsMouseCaptured && list.SelectedItem == list.Items[2] && list.SelectedItems.Count == 1, "release without dragging selects one file");
            check(MouseEvent(list, Mouse.PreviewMouseDownEvent) && list.SelectedItems.Count == 0, "pressing empty space starts a new box selection");
            MouseEvent(list, Mouse.PreviewMouseUpEvent);
        }
        list.UnselectAll();
    }

    internal static int Run()
    {
        var root = Directory.CreateTempSubdirectory("ResDock-files-test-");
        var log = Path.Combine(Path.GetTempPath(), "ResDock-files-test.txt");
        File.WriteAllText(log, "");
        void Check(bool ok, string test)
        {
            File.AppendAllText(log, (ok ? "PASS " : "FAIL ") + test + "\n");
            if (!ok) throw new Exception(test);
        }
        var app = new Application();
        var prefs = new Preferences(Path.Combine(root.FullName, "settings.json"));
        var dock = new DockWindow(new Pins(Path.Combine(root.FullName, "pins.txt")), prefs);
        using var session = new FileSession("test", null);
        dock.ContentRendered += async (_, _) =>
        {
            try
            {
                long? released = null;
                Check(!FileDragGuard.Stale(ref released, true, 0) &&
                      !FileDragGuard.Stale(ref released, true, 60000) &&
                      !FileDragGuard.Stale(ref released, false, 60100) &&
                      !FileDragGuard.Stale(ref released, true, 60200) &&
                      !FileDragGuard.Stale(ref released, false, 60300) &&
                       FileDragGuard.Stale(ref released, false, 61800), "drag guard allows held drags and catches missed releases");
                Check(!prefs.Load().LanSharing && !prefs.Load().DesktopOverlay, "both off by default");
                var changed = new DockOptions(DesktopOverlay: true, LanSharing: true);
                prefs.Save(changed);
                Check(prefs.Load() == changed, "options persist");
                var dir = root.CreateSubdirectory("Sample");
                dir.CreateSubdirectory("Music");
                dir.CreateSubdirectory("Pictures");
                File.WriteAllText(Path.Combine(dir.FullName, "Notes.txt"), "sample");
                using (var index = new SearchIndex([dir.FullName]))
                {
                    index.Enable(true, true);
                    Check((await index.Find("notes", default)).Length == 1, "index reads initial folder");
                    int oldRevision = index.Revision;
                    string original = Path.Combine(dir.FullName, "Notes.txt"), renamed = Path.Combine(dir.FullName, "Renamed.txt");
                    File.Move(original, renamed);
                    for (int i = 0; i < 60 && oldRevision == index.Revision; i++) await Task.Delay(50);
                    Check((await index.Find("notes", default)).Length == 0 &&
                        (await index.Find("renamed", default)).Single().FullPath == renamed &&
                        index.IncrementalRefreshes > 0, "watcher updates renamed files without rescanning all roots");
                    File.Move(renamed, original);
                }
                var page = await Task.Run(() => QuickLook.FirstPage(TestPdf(), default));
                Check(page.PixelWidth == 1500 && page.PixelHeight == 750, $"bounded first page PDF preview {page.PixelWidth}x{page.PixelHeight}");
                var notes = FileHost.List(dir.FullName);
                Check(new SmartSearch("content:sample").Find(notes).Length == 0 &&
                    new SmartSearch("content:sample", content: SearchIndex.ReadText(notes, default)).Find(notes).Single().Name == "Notes.txt",
                    "local text search only uses an opted-in index");
                Check(SmartSearch.Search(dir.FullName, "type:txt size:>4 notes", default) is [{ Name: "Notes.txt" }] &&
                    SmartSearch.Search(dir.FullName, "type:folder", default).Length == 2, "search type, name and size filters");
                Check(new SmartSearch("pc:CYLON date:today").Machine == "CYLON" && SearchWindow.Calculate("(14+6)*2") == "40" &&
                    SearchWindow.Calculate("not-a-command") == null, "peer scope and arithmetic");
                using (var services = new Components(dock, 0))
                {
                    var palette = new SearchWindow(dock, services);
                    palette.Show();
                    palette.Input.Text = "21*2";
                    Check(palette.Results.Items.OfType<SearchResult>().Any(item => item.Name == "42"), "universal search palette");
                    palette.Close();
                }
                await CheckLiveSearch(root, dock, Check);
                File.AppendAllText(log, $"Desktop view found: {Desktop.IconView().Handle != 0}\n");
                static Rect Tile(Button b) => new(Canvas.GetLeft(b), Canvas.GetTop(b), b.Width, b.Height);
                string layout = Path.Combine(root.FullName, "desktop.json");
                var panel = new ThisPcIcon(session, layout);
                Check(panel.OpenRecycleBin.Content as string == "Recycle Bin" && panel.Board.Children.Contains(panel.OpenRecycleBin) &&
                    !Tile(panel.OpenRecycleBin).IntersectsWith(Tile(panel.OpenDrives)), "Recycle Bin starts clear of This PC");
                var occupied = Tile(panel.OpenRecycleBin);
                string legacyLayout = Path.Combine(root.FullName, "legacy-desktop.json");
                File.WriteAllText(legacyLayout, System.Text.Json.JsonSerializer.Serialize(new[] {
                    new ThisPcIcon.Link("", "This PC", 10, 10), new ThisPcIcon.Link(dir.FullName, dir.Name, occupied.X, occupied.Y)
                }));
                var legacy = new ThisPcIcon(session, legacyLayout);
                var existing = legacy.Board.Children.OfType<Button>().Single(b => b.ToolTip as string == dir.FullName);
                Check(Tile(existing) == occupied && !Tile(legacy.OpenRecycleBin).IntersectsWith(occupied) &&
                    !Tile(legacy.OpenRecycleBin).IntersectsWith(Tile(legacy.OpenDrives)), "Recycle Bin finds free space around saved icons");
                legacy.Close();
                panel.Position(panel.OpenDrives, new Point(175, 160));
                panel.Position(panel.OpenRecycleBin, new Point(175, 30));
                panel.Pin(dir.FullName);
                panel.Close();
                var secondary = new ThisPcIcon(session, layout, new Desktop.Display("Test", new(0, 0, 800, 600), new(0, 0, 800, 600), false, 1));
                Check(!secondary.Board.Children.Contains(secondary.OpenRecycleBin), "secondary desktop omits Recycle Bin even with a saved position");
                secondary.Close();
                panel = new ThisPcIcon(session, layout);
                Check(Canvas.GetLeft(panel.OpenDrives) == 175 && Tile(panel.OpenRecycleBin).Location == new Point(175, 30) &&
                    panel.Board.Children.Count == 3, "This PC, Recycle Bin and shortcut survive reload");
                panel.Show();
                var shortcut = panel.Board.Children.OfType<Button>().Single(b => b != panel.OpenDrives && b != panel.OpenRecycleBin);
                panel.StackBy("type");
                Check(shortcut.Visibility == Visibility.Collapsed && panel.OpenRecycleBin.IsVisible, "type stack hides shortcuts and keeps Recycle Bin visible");
                panel.StackBy("");
                panel.RemoveShortcuts([panel.OpenRecycleBin, shortcut]);
                Check(panel.Board.Children.Count == 2 && panel.Board.Children.Contains(panel.OpenRecycleBin) && dir.Exists,
                    "removing shortcuts preserves Recycle Bin and the target folder");
                panel.UndoRemoval();
                Check(panel.Board.Children.Count == 3 && ThisPcIcon.Snap(new(111, 108)) == new Point(114, 112), "undo shortcut removal and grid alignment");
                Check(Desktop.Displays().Any(d => d.Primary && d.Scale > 0), "primary monitor and scaling");
                panel.ToggleWidgets(new(100, 100));
                for (int i = 0; i < 50 && panel.Widgets!.Memory.Text == "Memory"; i++) await Task.Delay(70);
                Check(panel.Widgets!.Memory.Text.Contains("RAM") && panel.Widgets.Ram.Value > 0, "resource widget reads memory");
                panel.ToggleWidgets(default);
                string deletedPath = Path.Combine(root.FullName, $"ResDock-restore-{Guid.NewGuid():N}.txt");
                File.WriteAllText(deletedPath, "restore fixture");
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(deletedPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin, Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
                panel.OpenRecycleBin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var binWindow = app.Windows.OfType<FileWindow>().Single();
                var bin = binWindow.Active;
                for (int i = 0; i < 100 && bin.Status.Text == "Loading…"; i++) await Task.Delay(50);
                Check(bin.InBin && bin.Heading.Text == "Recycle Bin" && bin.BinActions.IsVisible && !bin.Actions.IsVisible &&
                    bin.Items.ItemsSource != null && bin.DropDescription(null) == null, "Recycle Bin opens in Files with dedicated actions and no drops");
                var deleted = bin.Items.Items.Cast<FileView.Row>().Single(r => r.Name == Path.GetFileName(deletedPath) && r.OriginalFolder == root.FullName);
                Check(deleted.File.Modified > 0 && deleted.File.Length == 15, "deleted item has original name, folder, size and deletion date");
                var commands = new List<string>();
                bin.ContextFor(deleted, (name, _) => commands.Add(name));
                Check(commands.SequenceEqual(["Restore", "Properties", "Refresh"]) && bin.RestoreButton.IsEnabled, "recycled items cannot run normal file commands");
                commands.Clear();
                bin.ContextFor(null, (name, _) => commands.Add(name));
                Check(commands.Contains("Empty Recycle Bin…"), "bin offers empty command without executing it");
                bin.RestoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 120 && !File.Exists(deletedPath); i++) await Task.Delay(50);
                Check(File.Exists(deletedPath) && File.ReadAllText(deletedPath) == "restore fixture", "restore only the disposable test item");
                binWindow.Close();
                panel.OpenDrives.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var shell = app.Windows.OfType<FileWindow>().Single();
                var browser = shell.Active;
                for (int i = 0; i < 60 && browser.Items.ItemsSource == null; i++) await Task.Delay(50);
                Check(panel.IsVisible && browser.Location.Text.Trim() == "This PC" && browser.Items.Items.Count > 0,
                    "This PC opens ResDock drive list");
                var handle = new WindowInteropHelper(panel).Handle;
                var overview = new WindowOverview(dock, [new AppWindow(new WindowInteropHelper(shell).Handle,
                    (uint)Environment.ProcessId, Environment.ProcessPath!, "Test window")], false);
                overview.Show();
                await Task.Delay(150);
                Check(overview.Cards.Children.Count == 1, "overview renders window card");
                overview.Filter.Text = "nonmatching";
                Check(overview.Cards.Children.Count == 0, "filter removes thumbnail");
                overview.Close();
                var fitted = Desktop.Fit(new(-1920, 0, 0, 1040), 1.5, -.1, .5, .5);
                Check(fitted.Left == -960 && fitted.Top == 0 && fitted.Right == 0, "layout clamped on negative-coordinate monitor");
                var appearance = Appearance.From(changed) with { Accent = "not a colour", Motion = -1, Zoom = 120 };
                Check(appearance.Apply(changed) is { Accent: "", Motion: 0, Zoom: 30, LanSharing: true }, "theme constraints preserve sharing");
                var profile = Path.Combine(root.FullName, "fixture.resdock-theme");
                string json = System.Text.Json.JsonSerializer.Serialize(Appearance.From(changed));
                File.WriteAllText(profile, json);
                var imported = Appearance.Load(profile).Apply(new DockOptions());
                Check(!imported.LanSharing && !imported.DesktopOverlay && Appearance.From(imported) == Appearance.From(changed),
                    "theme round trip leaves machine preferences local");
                foreach (var invalid in new[] { "{", "{}", json[..^1] + ",\"LanSharing\":true}",
                    System.Text.Json.JsonSerializer.Serialize(appearance), new string(' ', 16385) })
                {
                    File.WriteAllText(profile, invalid);
                    try { Appearance.Load(profile); throw new Exception("Invalid theme imported"); }
                    catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
                }
                Check(true, "reject malformed, incomplete, oversized and out-of-scope profiles");
                foreach (int amount in new[] { 0, 58, 95 })
                {
                    dock.Configure(new DockOptions(Theme: "Glass", GlassTransparency: amount));
                    await Task.Delay(100);
                    var frame = shell.FileFrame;
                    var render = new RenderTargetBitmap((int)frame.ActualWidth, (int)frame.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    render.Render(frame);
                    var rgba = new byte[4];
                    render.CopyPixels(new Int32Rect(render.PixelWidth - 60, render.PixelHeight - 70, 1, 1), rgba, 4, 0);
                    Check(shell.AllowsTransparency && shell.Opacity == 1 && frame.Background == dock.Surface.Background &&
                        rgba[3] > 0 && Math.Abs(rgba[3] - (100 - amount) * 2.55) < 15 && BrowserAboveDesktop(shell, handle),
                        $"Files tracks {amount}% Glass with clickable background (alpha {rgba[3]})");
                }
                session.Browse(dir.FullName);
                var second = app.Windows.OfType<FileWindow>().Single(w => w != shell);
                var shellHandle = new WindowInteropHelper(shell).Handle;
                var secondHandle = new WindowInteropHelper(second).Handle;
                await Task.Delay(100);
                Check(!second.Topmost && BrowserAboveDesktop(second, shellHandle), "opening a folder raises it without pinning");
                shell.BringFolderForward();
                await Task.Delay(100);
                Check(!shell.Topmost && BrowserAboveDesktop(shell, secondHandle), "a previous folder can come back to the front");
                second.Refresh();
                await Task.Delay(100);
                Check(BrowserAboveDesktop(shell, secondHandle), "refreshing a background folder leaves it behind");
                Check(second.FileFrame.Background == shell.FileFrame.Background, "new Files window shares current Glass setting");
                var desktop = Desktop.Displays().First(d => d.Primary);
                var expected = new FolderPlacement(desktop.Key, 65, 87, 950, 620).Fit(desktop, second.MinWidth, second.MinHeight);
                Desktop.PositionFolder(secondHandle, expected);
                await Task.Delay(100);
                var originalBounds = Desktop.WindowBounds(secondHandle);
                second.Close();
                var positionKey = FolderPlacement.Key(dir.FullName, null);
                var positionsFile = Path.Combine(root.FullName, "positions-test.json");
                File.WriteAllText(positionsFile, System.Text.Json.JsonSerializer.Serialize(session.Library));
                var reloadedPositions = FilesLibrary.Load(positionsFile).Positions;
                Check(reloadedPositions.ContainsKey(positionKey) &&
                    reloadedPositions[positionKey].Fit(desktop, 700, 440) == originalBounds, "folder bounds survive a library reload");
                Check(positionKey == FolderPlacement.Key(dir.FullName.ToLowerInvariant() + Path.DirectorySeparatorChar, null)
                    && positionKey != FolderPlacement.Key(dir.FullName, new Peer("other", "other", "localhost", 0, default)) &&
                    FolderPlacement.Key("", null) != FolderPlacement.Key(null, null), "stable, device-specific folder positions");
                var clipped = new FolderPlacement("other", 5000, -220, 800, 500)
                    .Fit(new Desktop.Display("other", new(-1920,0,0,1080), new(-1920,0,0,1040), false, 1.5), 700, 440);
                Check(clipped == new Desktop.PixelRect(-1200, 0, 0, 750), "folder fits a scaled monitor left of the primary display");
                session.Browse(dir.FullName);
                var reopened = app.Windows.OfType<FileWindow>().Single(w => w != shell);
                await Task.Delay(160);
                var restored = Desktop.WindowBounds(new WindowInteropHelper(reopened).Handle);
                Check(restored == originalBounds, $"reopened folder restores position and size {restored} expected {originalBounds}");
                reopened.Close();
                shell.BringFolderForward();
                foreach (var theme in new[] { "Glass", "Blue" })
                {
                    dock.Configure(new DockOptions(Theme: theme, GlassTransparency: 42));
                    // Reproduce an attempted raise of the full-screen desktop surface.
                    SetWindowPos(handle, 0, 0, 0, 0, 0, 0x13);
                    await Task.Delay(100);
                    Check(BrowserAboveDesktop(shell, handle), theme + " keeps Files above the desktop after a raise");
                }
                Check(shell.FileFrame.Background is SolidColorBrush { Color.A: 255 }, "Blue restores opaque Files background");
                browser.Navigate(dir.FullName);
                for (int i = 0; i < 60 && browser.Items.Items.Count == 0; i++) await Task.Delay(50);
                Check(browser.Items.Items.Count == 3, browser.Status.Text);
                Check(Desktop.WindowBounds(shellHandle) == originalBounds, "single-pane navigation restores the destination position");
                foreach (var mode in new[] { "Icons", "List", "Details", "Columns" })
                {
                    browser.SetView(mode, false);
                    CheckSelection(browser.Items, mode, Check);
                }
                browser.SetView("Icons", false);
                browser.UpdateLayout();
                var folderItem = (ListBoxItem)browser.Items.ItemContainerGenerator.ContainerFromIndex(0);
                var otherItem = (ListBoxItem)browser.Items.ItemContainerGenerator.ContainerFromIndex(1);
                var destination = ((FileView.Row)folderItem.DataContext).File.FullPath;
                void Left(UIElement target, RoutedEvent kind) => target.RaiseEvent(
                    new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = kind });
                Left(folderItem, Mouse.PreviewMouseDownEvent);
                Left(otherItem, Mouse.PreviewMouseUpEvent);
                await Task.Delay(60);
                Check(browser.Items.Items.Count == 3, "releasing on another folder does not open it");
                Left(folderItem, Mouse.PreviewMouseDownEvent);
                Left(folderItem, Mouse.PreviewMouseUpEvent);
                for (int i = 0; i < 60 && browser.Items.Items.Count != 0; i++) await Task.Delay(50);
                Check(browser.Location.Text.EndsWith(destination) && browser.Items.Items.Count == 0,
                    "one left click navigates into a folder");
                var childBounds = new FolderPlacement(desktop.Key, 125, 35, 875, 560).Fit(desktop, 700, 440);
                Desktop.PositionFolder(shellHandle, childBounds);
                browser.Navigate(dir.FullName);
                Check(Desktop.WindowBounds(shellHandle) == originalBounds &&
                    session.Library.Positions[FolderPlacement.Key(destination, null)].Fit(desktop, 700, 440) == childBounds,
                    "parent and child keep independent positions");
                for (int i = 0; i < 60 && browser.Items.Items.Count != 3; i++) await Task.Delay(50);
                Check(browser.Items.Items.Count == 3, "return after single click");
                browser.Query.Text = "Music";
                Check(browser.Items.Items.Count == 1, "filter files by name");
                browser.Query.Clear();
                var row = (FileView.Row)browser.Items.Items[0];
                var menu = browser.ContextFor(row);
                DockWindow.StyleMenu(menu, row.Name);
                Check(menu.Items.Count >= 5 && menu.Template != null, "styled folder context menu");
                Check(FileView.FolderTarget(FileView.CreateShortcut(row.File.FullPath, root.FullName)) == row.File.FullPath, "create and resolve Windows folder shortcut");
                browser.Items.SelectedIndex = -1;
                browser.UpdateLayout();
                var view = (FrameworkElement)shell.Content;
                var shot = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                shot.Render(view);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(shot));
                using (var output = File.Create(Path.Combine(Path.GetTempPath(), "ResDock-files-test.png"))) png.Save(output);
                var note = browser.Items.Items.Cast<FileView.Row>().Single(f => f.Name == "Notes.txt");
                browser.Items.SelectedItem = note;
                var paletteForFile = shell.Palette();
                paletteForFile.Show();
                paletteForFile.Query.Text = "quick selection";
                Check(paletteForFile.Choices.Items.Count == 1 && paletteForFile.Scope.Text.Contains(dir.FullName),
                    "command palette scopes selection to the active folder");
                var previewCommand = (FileCommand)paletteForFile.Choices.SelectedItem;
                paletteForFile.Close();
                browser.Items.SelectedIndex = -1;
                previewCommand.Run();
                Check(!app.Windows.OfType<QuickLook>().Any(), "stale palette command cannot act on a different selection");
                browser.Items.SelectedItem = note;
                previewCommand.Run();
                var quick = app.Windows.OfType<QuickLook>().Single();
                for (int i = 0; i < 60 && quick.Document.Text == ""; i++) await Task.Delay(50);
                Check(quick.Document.Text == "sample", "Quick Look bounded text");
                quick.Step(1);
                Check(quick.NameLabel.Text == "Music", "Quick Look wraps through filtered view");
                quick.Close();
                var album = dir.CreateSubdirectory(Path.Combine("Music", "Album"));
                File.WriteAllBytes(Path.Combine(album.FullName, "track.bin"), new byte[4096]);
                var music = browser.Items.Items.Cast<FileView.Row>().Single(r => r.Name == "Music");
                var pictures = browser.Items.Items.Cast<FileView.Row>().Single(r => r.Name == "Pictures");
                Check(browser.FolderSizes.IsChecked == false && music.ScanText == null, "folder size scan defaults off");
                browser.Items.SelectedItem = music;
                void Sizes(bool on)
                {
                    browser.FolderSizes.IsChecked = on;
                    browser.FolderSizes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                Sizes(true);
                Sizes(false);
                await Task.Delay(80);
                Check(music.ScanText == null, "stopped scan cannot publish stale totals");
                Sizes(true);
                for (int i = 0; i < 60 && pictures.ScanText != "0 B"; i++) await Task.Delay(50);
                Check(music.SortSize == 4096 && pictures.Detail == "0 B" && ReferenceEquals(browser.Items.SelectedItem, music),
                    "recursive totals include nested files, preserve selection and show empty folders");
                browser.Items.Items.SortDescriptions.Add(new(nameof(FileView.Row.SortSize), System.ComponentModel.ListSortDirection.Descending));
                Check(ReferenceEquals(browser.Items.Items[0], music), "size sort uses recursive bytes");
                browser.Items.Items.SortDescriptions.Clear();
                Sizes(false);
                Check(music.Detail == "Folder", "turning off clears totals");
                browser.Query.Text = "Music";
                browser.EnterSpring((FileView.Row)browser.Items.Items[0], new(20, 15));
                for (int i = 0; i < 60 && browser.Items.ItemsSource == null; i++) await Task.Delay(50);
                browser.EnterSpring((FileView.Row)browser.Items.Items[0], new(40, 20));
                Check(browser.Folder == album.FullName, "nested spring navigation reaches second folder");
                browser.EndSpring(false);
                for (int i = 0; i < 60 && browser.Items.ItemsSource == null; i++) await Task.Delay(50);
                Check(browser.Folder == dir.FullName && browser.Query.Text == "Music" && browser.Items.Items.Count == 1 &&
                    File.ReadAllText(note.File.FullPath) == "sample", "cancel nested spring restores filter, location and source");
                browser.Query.Clear();
                var split = shell.OtherPane();
                var splitBounds = Desktop.WindowBounds(shellHandle);
                session.Library.Positions[FolderPlacement.Key(root.FullName, null)] = new FolderPlacement(desktop.Key, 1, 1, 720, 450);
                split.Navigate(root.FullName);
                Check(Desktop.WindowBounds(shellHandle) == splitBounds, "split pane navigation keeps window position");
                for (int i = 0; i < 80 && split.Items.ItemsSource == null; i++) await Task.Delay(40);
                Check(shell.SplitVisible && split.Folder == root.FullName && browser.Folder == dir.FullName && browser.Items.Items.Count == 3,
                    "independent split folders and stale navigation discarded");
                split.SetView("Details");
                split.Query.Text = "Sample";
                Check(split.Items.Items.Count == 1 && browser.Query.Text == "", "independent filters and views");
                shell.SaveTabs();
                Check(session.Library.Saved is { Left.Length: 1, Right.Length: 1 }, "split workspace saved");
                split.Query.Clear();
                shell.UpdateLayout();
                var splitImage = new RenderTargetBitmap((int)shell.ActualWidth, (int)shell.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                splitImage.Render(shell);
                var splitPng = new PngBitmapEncoder();
                splitPng.Frames.Add(BitmapFrame.Create(splitImage));
                using (var output = File.Create(Path.Combine(Path.GetTempPath(), "ResDock-split-test.png"))) splitPng.Save(output);
                shell.ToggleSplit();
                Check(!shell.SplitVisible && shell.Panes.Count() == 2 && shell.Active == split, "merging panes keeps both tabs");
                shell.NewTab(dir.FullName, null);
                shell.RestoreTabs(session.Library.Saved!);
                Check(shell.Panes.Count() == 5 && shell.SplitVisible, "restore workspace alongside current tabs");
                var massive = shell.Active;
                for (int i = 0; i < 60 && massive.Items.ItemsSource == null; i++) await Task.Delay(50);
                massive.Present(Enumerable.Range(1, 100000).Select(i => new FileView.Row(new FileEntry($"item-{i}", false, i, 0), null)).ToArray());
                massive.UpdateLayout();
                Check(massive.Items.Items.Count == 100000 && massive.Items.ItemContainerGenerator.ContainerFromIndex(90000) == null, "100,000 virtualised entries");
                var sampleInfo = FileHost.Info(note.File.FullPath);
                var rename = FileView.PlanRename([sampleInfo], "{n}-{name}");
                await browser.RenameSet(null, rename);
                Check(File.Exists(rename[0].Target) && !File.Exists(sampleInfo.FullPath), "batch rename keeps extension");
                await browser.UndoRename();
                Check(File.ReadAllText(sampleInfo.FullPath) == "sample", "undo rename preserves file");
                await browser.RenameSet(null, rename);
                File.AppendAllText(rename[0].Target, " changed");
                bool refused = false;
                try { await browser.UndoRename(); } catch (IOException) { refused = true; }
                Check(refused && File.Exists(rename[0].Target), "undo refuses changed file");
                File.Move(rename[0].Target, sampleInfo.FullPath);
                File.WriteAllText(sampleInfo.FullPath, "sample");
                bool offline = false;
                try { new LocationRef(dir.FullName, "missing", "Offline").Resolve(session); } catch (IOException) { offline = true; }
                Check(offline, "missing peer cannot fall back to a local path");
                Check(QuickLook.ReadSize(note.File with { Length = 900000 }) == QuickLook.MaxText &&
                    QuickLook.ReadSize(note.File with { FullPath = "x.exe" }) == 0 &&
                    QuickLook.Decode("dock.png", File.ReadAllBytes(Path.Combine(Path.GetTempPath(), "ResDock-files-test.png"))) is BitmapImage,
                    "image decoding, text cap and executable exclusion");
                panel.AddPortal(dir.FullName, null);
                var portal = panel.Portals.Single();
                for (int i = 0; i < 60 && portal.Entries.Items.Count != 3; i++) await Task.Delay(50);
                Check(portal.Entries.Items.Count == 3, "portal lists local folder");
                CheckSelection(portal.Entries, "Portal", Check);
                File.WriteAllText(Path.Combine(dir.FullName, "added.txt"), "change");
                for (int i = 0; i < 70 && portal.Entries.Items.Count != 4; i++) await Task.Delay(50);
                Check(portal.Entries.Items.Count == 4, "portal follows filesystem changes");
                portal.Place(portal.Layout with { Width = 470, Y = 32 });
                panel.SavePortals();
                panel.Close();
                var reloaded = new ThisPcIcon(session, layout);
                Check(reloaded.Portals.Single().Layout.Width == 470, "portal layout survives restart");
                reloaded.RemovePortal(reloaded.Portals.Single());
                reloaded.Close();
                using var service = new LanService(root.FullName);
                var nearby = new NearbyWindow(session, service);
                nearby.Show();
                await Task.Delay(150);
                Check(nearby.IsVisible && !service.Paired.Any(), "nearby window and isolated trust store");
                nearby.Close();
                using var other = new LanService(root.CreateSubdirectory("second").FullName);
                service.Pair(other.Self with { Name = "CYLON" }, true);
                other.Pair(service.Self, true);
                var dest = root.CreateSubdirectory("Receive");
                session.UseLocalTestService(service, root.FullName);
                var devices = new NearbyWindow(session, service);
                devices.Show();
                devices.Known.SelectedIndex = 0;
                devices.AddShelf(null, [dest.FullName, dest.FullName]);
                devices.AddShelf(other.Self, [dest.FullName]);
                for (int i = 0; i < 60 && !devices.PeerDescription.Text.Contains("Online"); i++) await Task.Delay(50);
                Check(devices.PeerDescription.Text.Contains("Online") && devices.Shelf.Items.Count == 2,
                    "device storage and shelf distinguish source PCs");
                Check(devices.ClipSharing.IsChecked == false && devices.Handoff.IsChecked == false, "device features start off");
                var deviceImage = new RenderTargetBitmap((int)devices.ActualWidth, (int)devices.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                deviceImage.Render(devices);
                var devicePng = new PngBitmapEncoder();
                devicePng.Frames.Add(BitmapFrame.Create(deviceImage));
                using (var output = File.Create(Path.Combine(Path.GetTempPath(), "ResDock-devices-test.png"))) devicePng.Save(output);
                var syncDialog = new SyncWindow(session, service, other.Self) { Owner = devices };
                syncDialog.Show();
                Check(!syncDialog.ApplyButton.IsEnabled && syncDialog.Both.IsChecked == false, "sync requires preview and starts one-way");
                syncDialog.Close();
                devices.Close();
                var computers = new ThisPcIcon(session, layout);
                computers.Show();
                var device = computers.Board.Children.OfType<Button>().Single(b => b.Tag is Peer);
                Check(device.Content as string == "CYLON" && device.ContentTemplate == computers.OpenDrives.ContentTemplate,
                    "paired computer uses This PC artwork and its own name");
                Check(Canvas.GetTop(device) > 10, "device placed clear of existing shortcut");
                computers.Position(device, new Point(330, 12));
                computers.Save();
                computers.UpdateDevices();
                device = computers.Board.Children.OfType<Button>().Single(b => b.Tag is Peer);
                Check(Canvas.GetLeft(device) == 330, "paired icon retains its position");
                device.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var remote = app.Windows.OfType<FileWindow>().Single(v => v.Remote).Active;
                for (int i = 0; i < 80 && remote.Items.ItemsSource == null; i++) await Task.Delay(50);
                Check(remote.Heading.Text == "CYLON" && remote.Items.Items.Count > 0, "paired desktop icon opens remote drives");
                Check(remote.Items.Items.Cast<FileView.Row>().Any(r => r.HasCapacity && r.UsedPercent is >= 0 and <= 100),
                    "paired drive capacity and usage");
                static ProgressBar? FindUsage(DependencyObject obj)
                {
                    if (obj is ProgressBar bar) return bar;
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
                        if (FindUsage(VisualTreeHelper.GetChild(obj, i)) is { } found) return found;
                    return null;
                }
                foreach (var mode in new[] { "Icons", "Details", "List", "Columns" })
                {
                    remote.SetView(mode, false);
                    remote.UpdateLayout();
                    var bar = FindUsage(remote.Items);
                    Check(bar is { ActualWidth: > 0, ActualHeight: > 0, DataContext: FileView.Row drive } &&
                        drive.HasCapacity && Math.Abs(bar.Value - drive.UsedPercent) < .01, mode + " displays drive usage");
                }
                remote.SetView("Icons", false);
                var remoteSize = await session.Request(other.Self, new("folder-size", album.FullName));
                Check(remoteSize.Size is { Bytes: 4096, Partial: false }, "paired PC measures folder over TLS");
                remote.Navigate(dest.FullName, other.Self);
                for (int i = 0; i < 60 && remote.Items.ItemsSource == null; i++) await Task.Delay(50);
                Check(remote.Status.Text.Contains("Paired device"), "paired folder in second window");
                var sample = Path.Combine(dir.FullName, "Notes.txt");
                remote.AcceptFiles(new DataObject(DataFormats.FileDrop, new[] { sample }), null);
                var target = Path.Combine(dest.FullName, "Notes.txt");
                for (int i = 0; i < 100 && !File.Exists(target); i++) await Task.Delay(50);
                Check(File.ReadAllText(target) == "sample", "browser file drop through paired connection");
                for (int i = 0; i < 60 && remote.Items.Items.Count == 0; i++) await Task.Delay(50);
                Check(remote.Items.Items.Count == 1, "browser shows copied item");
                remote.PreviewItem((FileView.Row)remote.Items.Items[0]);
                var preview = app.Windows.OfType<QuickLook>().Single();
                for (int i = 0; i < 60 && preview.Document.Text == ""; i++) await Task.Delay(50);
                Check(preview.Document.Text == "sample", "paired preview over TLS");
                preview.Close();
                computers.AddPortal(dest.FullName, other.Self);
                var pairedPortal = computers.Portals.Single();
                for (int i = 0; i < 60 && pairedPortal.Entries.Items.Count == 0; i++) await Task.Delay(50);
                Check(pairedPortal.Entries.Items.Count == 1, "paired portal lists by identity");
                Check(remote.DropDescription(null) is { } hint && hint.Contains("CYLON") && hint.Contains(dest.FullName),
                    "drag feedback includes destination PC and folder");
                service.Pair(other.Self, false);
                remote.UpdatePlaces();
                Check(remote.Device?.Id == other.Self.Id && remote.Folder == dest.FullName && remote.Items.Items.Count == 0 &&
                    remote.DropDescription(null) == null, "unpair clears results and never redirects a drop to this PC");
                pairedPortal.Refresh();
                Check(pairedPortal.Entries.Items.Count == 0, "unpair clears remote portal");
                computers.RemovePortal(pairedPortal);
                computers.UpdateDevices();
                Check(computers.Board.Children.Count == 3 && computers.OpenRecycleBin.IsVisible, "unpair removes device icon and keeps Recycle Bin");
                computers.Close();
                shell.Close();
                session.Dispose();
                dock.Close();
            }
            catch (Exception e) { File.AppendAllText(log, e.ToString()); app.Shutdown(21); }
        };
        try { return app.Run(dock); }
        finally { root.Delete(true); }
    }
}
