namespace ResDock;

internal static class PinTest
{
    internal static int Run()
    {
        var root = Directory.CreateTempSubdirectory("ResDock-pin-test-").FullName;
        string log = Path.Combine(Path.GetTempPath(), "ResDock-pins-test.txt");
        File.WriteAllText(log, "");
        void Check(bool success, string test)
        {
            File.AppendAllText(log, (success ? "PASS " : "FAIL ") + test + "\n");
            if (!success) throw new InvalidOperationException(test);
        }
        try
        {
            string path = Path.Combine(root, "pins.txt");
            var store = new Pins(path);
            var prefs = new Preferences(Path.Combine(root, "settings.json"));
            Check(prefs.Load().SyncWindowsPins, "sync defaults on");
            prefs.Save(new DockOptions(SyncWindowsPins: false));
            Check(!prefs.Load().SyncWindowsPins, "sync disabled persists");
            string a = Path.Combine(root, "one.exe"), b = Path.Combine(root, "two.exe"), c = Path.Combine(root, "three.exe");
            string link = Path.Combine(root, "two.lnk"), pkg = Desktop.AppsPrefix + "Test_family!App";
            store.Save([a, c]);
            var local = new PinOverlay(store);
            local.Enable(true);
            WindowsPin One(string item) => new(item, item, item);
            PinSnapshot Make(params WindowsPin[] items) => new(items.ToList(), new(StringComparer.OrdinalIgnoreCase), items.Length);
            var linked = WindowsPins.Link(link, b, "", null);
            var initial = Make(One(a.ToUpperInvariant()), linked, One(b), new(pkg, pkg, pkg, c));
            local.Update(initial);
            Check(local.Visible.SequenceEqual([a, c, b]) && local.LaunchPath(b) == link, "manual, executable, link and package identity");
            var args = WindowsPins.Link(link, b, "--other", null);
            Check(args.Key != linked.Key && args.Path == link, "argument-specific shortcut identity");
            local.Update(Make(One(b), One(pkg)));
            Check(local.Visible.SequenceEqual([a, c, b, pkg]), "new Windows pin appears");
            local.Update(Make(One(pkg), One(b)));
            Check(local.Visible.SequenceEqual([a, c, pkg, b]), "Windows order until local override");
            local.Edit([a, b, c, pkg]);
            local.Edit([a, b, c]);
            local = new PinOverlay(store);
            local.Enable(true);
            local.Update(Make(One(pkg), One(b)));
            Check(local.Visible.SequenceEqual([a, b, c]), "local reorder and hidden import survive restart");
            local.Enable(false);
            Check(local.Visible.SequenceEqual([a, c]), "disable removes imports only");
            local.Enable(true);
            local.Update(Make(One(a)));
            Check(local.Visible.SequenceEqual([a, c]) && store.Load().SequenceEqual([a, c]), "Windows removal leaves manual pins intact");
            local.Update(Make(One(pkg), One(a)));
            Check(local.Visible.Contains(pkg), "explicit Windows re-pin returns after observed removal");
            local.Edit([c, pkg]);
            local.Update(Make(One(a), One(pkg)));
            Check(!local.Visible.Contains(a) && store.Load().SequenceEqual([c]), "local unpin suppresses equivalent import");
            Check(WindowsPins.Parse([255])?.Count == 0 && WindowsPins.Parse([0, 1, 0, 0, 0, 0, 255]) == null &&
                WindowsPins.Parse([0, 4, 0, 0, 0, 12, 0, 0, 0, 255]) == null, "empty and malformed source handling");

            var manual = new Pins().Load().ToArray();
            byte[]? fixture = [255];
            var scanner = new WindowsPins(() => fixture);
            Check(scanner.Read(manual)?.SourceCount == 0, "empty source");
            fixture = WindowsPins.ReadFavorites();
            var live = Task.Run(() => scanner.Read(manual)).GetAwaiter().GetResult();
            Check(live != null, "read live taskband in background");
            Check(ReferenceEquals(live, scanner.Read(manual)), "unchanged source cached");
            fixture = [0, 0];
            Check(scanner.Read(manual) == null, "incomplete refresh ignored");
            fixture = [255];
            Check(scanner.Read(manual)?.SourceCount == 0, "detect removal without waiting for cache timeout");
            var liveStore = new Pins(Path.Combine(root, "live.txt"));
            liveStore.Save(manual.ToList());
            var compare = new PinOverlay(liveStore);
            compare.Enable(true);
            compare.Update(live!);
            Check(compare.Visible.Take(manual.Length).SequenceEqual(manual), "live projection preserves manual order");
            File.AppendAllText(log, $"Windows {live!.SourceCount}, resolved {live.Items.Count}, manual {manual.Length}, merged {compare.Visible.Count}\n");
            foreach (var item in live.Items)
            {
                string name = Desktop.IsPackage(item.Path) ? Desktop.AppInfo(item.Path).Name : Pins.Label(item.Launch);
                File.AppendAllText(log, $"{name} {(compare.Imported(item.Path) ? "added" : "merged")} {(Desktop.IsPackage(item.Path) || File.Exists(item.Path) ? "" : "target unavailable")}\n");
            }
            return 0;
        }
        catch (Exception e) { File.AppendAllText(log, e.ToString()); return 17; }
        finally { Directory.Delete(root, true); }
    }
}
