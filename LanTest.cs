using System.Security.Cryptography;
namespace ResDock;

internal static class LanTest
{
    internal static async Task<int> Advertise()
    {
        var root = Directory.CreateTempSubdirectory("ResDock-advertise-");
        var log = Path.Combine(Path.GetTempPath(), "ResDock-discovery-test.txt");
        try
        {
            using var service = new LanService(root.FullName, advertise: true);
            await Task.Delay(8500);
            File.WriteAllText(log, $"Announcements sent: {service.Announcements}. Nearby: {service.Visible.Count()}. Trusted: {service.Paired.Count()}.");
            return service.Announcements > 0 && !service.Paired.Any() ? 0 : 22;
        }
        catch (Exception ex) { File.WriteAllText(log, ex.Message); return 22; }
        finally { root.Delete(true); }
    }

    internal static async Task<int> Run()
    {
        var root = Directory.CreateTempSubdirectory("ResDock-transfer-");
        var log = Path.Combine(Path.GetTempPath(), "ResDock-lan-test.txt");
        File.WriteAllText(log, "");
        void Check(bool ok, string label)
        {
            File.AppendAllText(log, (ok ? "PASS " : "FAIL ") + label + "\n");
            if (!ok) throw new Exception(label);
        }
        async Task Reject(Func<Task> call, string label)
        {
            try { await call(); }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or System.Net.Sockets.SocketException)
            { Check(true, label); return; }
            throw new Exception("Expected refusal: " + label);
        }
        try
        {
            using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var token = ct.Token;
            var aDir = root.CreateSubdirectory("alpha").FullName;
            var bDir = root.CreateSubdirectory("beta").FullName;
            var output = root.CreateSubdirectory("to").FullName;
            var back = root.CreateSubdirectory("back").FullName;
            using var a = new LanService(aDir);
            using var b = new LanService(bDir);
            using var transfer = new Transfers(() => a);
            var list = new FileRequest("list", output);
            Check(a.Match(b.Self) == b.Match(a.Self), "pairing codes match");
            a.Pair(b.Self, true);
            await Reject(() => a.Call(b.Self, list, null, token), "one-sided pairing refused");
            b.Pair(a.Self, true);
            Check((await a.Call(b.Self, list, null, token)).Items?.Length == 0, "mutual TLS directory listing");
            await Reject(() => a.Call(b.Self, new("list", @"\\invalid\share"), null, token), "reject UNC");
            await Reject(() => a.Call(b.Self, new("folder", output, ".."), null, token), "reject traversal");
            var data = RandomNumberGenerator.GetBytes(FileHost.Chunk * 4 + 12345);
            var path = Path.Combine(root.FullName, "large.bin");
            await File.WriteAllBytesAsync(path, data);
            var hash = SHA256.HashData(data);
            int parts = 0;
            await transfer.Copy(null, path, b.Self, output, _ => Interlocked.Increment(ref parts), token);
            string there = Path.Combine(output, "large.bin");
            Check(parts == 5 && SHA256.HashData(File.ReadAllBytes(there)).SequenceEqual(hash), "five chunks verified after upload");
            await transfer.Copy(b.Self, there, null, back, _ => { }, token);
            Check(SHA256.HashData(File.ReadAllBytes(Path.Combine(back, "large.bin"))).SequenceEqual(hash), "download matches");
            var sample = Path.Combine(root.FullName, "Notes.txt");
            File.WriteAllText(sample, "new");
            File.WriteAllText(Path.Combine(output, "Notes.txt"), "existing");
            await transfer.Copy(null, sample, b.Self, output, _ => { }, token);
            Check(File.ReadAllText(Path.Combine(output, "Notes.txt")) == "existing" &&
                File.ReadAllText(Path.Combine(output, "Notes (2).txt")) == "new", "duplicate names never overwrite");
            string pending = (await a.Call(b.Self, new("begin", output, "partial", 100), null, token)).Value!;
            await Reject(() => a.Call(b.Self, new("finish", pending), null, token), "incomplete file cannot commit");
            Check(!File.Exists(Path.Combine(output, "partial")) && !Directory.EnumerateFiles(output, "*.part").Any(),
                "failed upload removes staging file");
            using (var interrupted = new CancellationTokenSource())
            {
                try
                {
                    await transfer.Copy(null, path, b.Self, back, _ => interrupted.Cancel(), interrupted.Token);
                    throw new IOException("Expected cancellation");
                }
                catch (OperationCanceledException) { }
            }
            Check(Directory.EnumerateFiles(back).Count() == 1, "cancelled upload leaves no partial files");
            var dir = root.CreateSubdirectory("nested");
            File.WriteAllText(Path.Combine(dir.FullName, "empty.txt"), "");
            await transfer.Copy(null, dir.FullName, b.Self, output, _ => { }, token);
            Check(File.Exists(Path.Combine(output, "nested", "empty.txt")), "folder and zero-byte file");
            var found = await transfer.Request(b.Self, new("search", output, "type:txt empty"), token);
            Check(found.Items is [{ Name: "empty.txt" }], "paired search executes on the receiving PC");
            await a.Call(b.Self, new("rename", there, "moved.bin"), null, token);
            Check(File.Exists(Path.Combine(output, "moved.bin")), "rename");
            await a.Call(b.Self, new("delete", Path.Combine(output, "moved.bin")), null, token);
            Check(!File.Exists(Path.Combine(output, "moved.bin")), "delete");
            using var again = new LanService(aDir);
            Check(again.Self.Id == a.Self.Id && again.Trusted(b.Self), "identity and peers survive reload");
            var resumeFolder = root.CreateSubdirectory("checkpoint").FullName;
            var journal = new TransferJournal(root.CreateSubdirectory("jobs").FullName);
            var job = new TransferPlan { To = b.Self.Id, Folder = resumeFolder, Paths = [path] };
            using (var pause = new CancellationTokenSource())
            {
                try { await transfer.Run(job, null, b.Self, journal, pause.Token, _ => pause.Cancel()); }
                catch (OperationCanceledException) { }
            }
            var partial = Directory.GetFiles(resumeFolder, "*.part").Single();
            Check(!File.Exists(Path.Combine(resumeFolder, "large.bin")) && job.Parts[0].Hashes.Count > 0, "pause preserves hidden staged chunks");
            var restored = journal.Load().Single();
            using (var restarted = new Transfers(() => again))
                await restarted.Run(restored, null, b.Self, journal, token);
            Check(restored.Finished && restored.Reused > 0 && !File.Exists(partial) &&
                SHA256.HashData(File.ReadAllBytes(Path.Combine(resumeFolder, "large.bin"))).SequenceEqual(hash), "worker restart reuses verified chunks and final hash matches");
            var ioFolder = root.CreateSubdirectory("write-failure").FullName;
            var failed = new TransferPlan { Folder = ioFolder, Paths = [path] };
            await Reject(() => transfer.Run(failed, null, null, journal, token, _ => throw new IOException("Simulated write failure", unchecked((int)0x80070070))),
                "I/O failure after verified chunk interrupts copy");
            Check(!File.Exists(Path.Combine(ioFolder, "large.bin")), "interrupted I/O never exposes final name");
            var retry = journal.Load().Single(j => j.Id == failed.Id);
            await transfer.Run(retry, null, null, journal, token);
            Check(retry.Reused > 0 && SHA256.HashData(File.ReadAllBytes(Path.Combine(ioFolder, "large.bin"))).SequenceEqual(hash),
                "retry after simulated I/O failure preserves content");
            var changed = new TransferPlan { Folder = resumeFolder, Paths = [path] };
            using (var pause = new CancellationTokenSource())
            {
                try { await transfer.Run(changed, null, null, journal, pause.Token, _ => pause.Cancel()); }
                catch (OperationCanceledException) { }
            }
            File.AppendAllText(path, "changed");
            await Reject(() => transfer.Run(changed, null, null, journal, token), "changed source refused on resume");
            await transfer.Discard(changed, null, token);
            Check(!Directory.GetFiles(resumeFolder, "*.part").Any(), "explicit cancel deletes only that partial");
            var replace = new TransferPlan { Folder = resumeFolder, Paths = [sample], Conflict = Conflict.Replace };
            File.WriteAllText(Path.Combine(resumeFolder, "Notes.txt"), "original");
            await transfer.Run(replace, null, null, journal, token);
            Check(File.ReadAllText(Directory.GetFiles(resumeFolder, "*.bak").Single()) == "original", "replace creates recoverable backup");
            var moveFolder = root.CreateSubdirectory("move-me").FullName;
            var moveSource = Path.Combine(moveFolder, "move.txt");
            File.WriteAllText(moveSource, "verified");
            await Reject(() => transfer.Request(null, new("removeVerified", moveSource, Length: 8,
                Modified: File.GetLastWriteTimeUtc(moveSource).Ticks, Hash: "wrong")), "bad content proof retains original");
            var move = new TransferPlan { Folder = resumeFolder, To = b.Self.Id, Paths = [moveFolder], Move = true };
            await transfer.Run(move, null, b.Self, journal, token);
            Check(!Directory.Exists(moveFolder) && File.ReadAllText(Path.Combine(resumeFolder, "move-me", "move.txt")) == "verified",
                "verified folder move removes only originals after destination check");
            var swapped = root.CreateSubdirectory("swapped").FullName;
            var swappedTarget = root.CreateSubdirectory("swapped-copy").FullName;
            var cleanup = new TransferPlan
            {
                From = b.Self.Id, Folder = root.FullName, Paths = [swapped], Planned = true, Move = true,
                Parts = [new TransferPart { Source = FileHost.Info(swapped), Folder = root.FullName, Complete = true, Result = swappedTarget }]
            };
            Directory.Delete(swapped);
            File.WriteAllText(swapped, "unrelated new file");
            await Reject(() => transfer.Run(cleanup, b.Self, null, journal, token), "move cleanup refuses a file in place of the source folder");
            Check(File.ReadAllText(swapped) == "unrelated new file", "replacement file survives remote move cleanup");
            File.Delete(swapped);
            Directory.CreateDirectory(swapped);
            Directory.Delete(swappedTarget);
            await Reject(() => transfer.Run(cleanup, b.Self, null, journal, token), "missing destination folder blocks source cleanup");
            Check(Directory.Exists(swapped), "source directory retained after destination disappeared");
            var message = Connections.Packet("clipboard", "test value");
            await Reject(() => a.Call(b.Self, message, null, token), "pairing alone does not enable clipboard sharing");
            b.Connections.Configure(a.Self.Id, new(Clipboard: true, Handoff: true));
            await Reject(() => a.Call(b.Self, message with { Modified = DateTime.UtcNow.AddMinutes(-3).Ticks }, null, token),
                "expired clipboard text refused");
            await a.Call(b.Self, message, null, token);
            Check(b.Connections.Latest(a.Self.Id, "clipboard")?.Text == "test value", "paired clipboard inbox isolated from Windows clipboard");
            await Reject(() => a.Call(b.Self, message, null, token), "duplicate clipboard delivery refused");
            await Reject(() => a.Call(b.Self, Connections.Packet("clipboard", "text", true), null, token), "manual inbox does not enable automatic updates");
            int automatic = 0;
            b.Connections.AutoReceived += (_, _) => Interlocked.Increment(ref automatic);
            b.Connections.Configure(a.Self.Id, new(true, true, true));
            var auto = Connections.Packet("clipboard", "sync test", true);
            await a.Call(b.Self, auto, null, token);
            await Reject(() => a.Call(b.Self, auto, null, token), "automatic clipboard echo refused");
            Check(automatic == 1, "automatic inbox only signals once");
            b.Connections.Configure(a.Self.Id, new(true, false, true));
            await Reject(() => a.Call(b.Self, Connections.Packet("clipboard", "paused", true), null, token), "paused clipboard refused");
            await a.Call(b.Self, Connections.Packet("handoff", output), null, token);
            Check(b.Connections.Latest(a.Self.Id, "handoff")?.Text == output, "handoff stays in the inbox");
            var sourceDir = root.CreateSubdirectory("sync-local").FullName;
            var targetDir = root.CreateSubdirectory("sync-remote").FullName;
            var syncRoot = root.CreateSubdirectory("sync-state").FullName;
            var left = Path.Combine(sourceDir, "shared.txt");
            var right = Path.Combine(targetDir, "shared.txt");
            File.WriteAllText(left, "first");
            var pair = new SyncPair(b.Self.Id, sourceDir, targetDir, true);
            var sync = new FolderSync(transfer, b.Self, pair, syncRoot);
            Task Queue(TransferPlan p) => transfer.Run(p, p.From == null ? null : b.Self, p.To == null ? null : b.Self, journal, token);
            await sync.Preview(token);
            Check(!File.Exists(right) && sync.Changes.Single().Action == "Send", "sync preview makes no changes");
            await sync.Apply(Queue, token);
            Check(File.ReadAllText(right) == "first", "initial sync sends new files");
            File.WriteAllText(right, "second");
            sync = new FolderSync(transfer, b.Self, pair, syncRoot);
            await sync.Preview(token);
            await sync.Apply(Queue, token);
            Check(File.ReadAllText(left) == "second" && Directory.GetFiles(sourceDir, "*.bak").Length == 1, "two-way sync receives remote edit with backup");
            File.Delete(left);
            await sync.Preview(token);
            await sync.Apply(Queue, token);
            Check(!File.Exists(left) && File.Exists(right), "sync never propagates deletion");
            sync.RestoreMissing(sync.Changes.Single());
            Check(!File.Exists(left), "recovery requires apply");
            await sync.Apply(Queue, token);
            Check(File.ReadAllText(left) == "second", "explicit recovery copies surviving version");
            File.WriteAllText(right, "edited");
            await sync.Preview(token);
            await Reject(() => sync.Apply(p =>
            {
                var stamp = File.GetLastWriteTimeUtc(left);
                File.WriteAllText(left, "newest");
                File.SetLastWriteTimeUtc(left, stamp);
                return Queue(p);
            }, token), "queued sync detects same-size destination edits with original timestamp");
            Check(File.ReadAllText(left) == "newest", "changed destination retained");
            File.WriteAllText(left, "one");
            File.WriteAllText(right, "two");
            await sync.Preview(token);
            await sync.Apply(Queue, token);
            Check(sync.Changes.Single().Action == "Conflict" && File.ReadAllText(left) == "one" && File.ReadAllText(right) == "two", "offline conflict preserves both versions");
            File.Delete(right);
            await sync.Preview(token);
            await sync.Apply(Queue, token);
            Check(!File.Exists(right) && File.ReadAllText(left) == "one", "deletion cannot erase a surviving edit");
            using var third = new LanService(root.CreateSubdirectory("third").FullName);
            a.Pair(third.Self, true);
            third.Pair(a.Self, true);
            third.Pair(b.Self, true);
            b.Pair(third.Self, true);
            var lease = new FileRequest("stage", output, "lease.bin", 0, Token: Guid.NewGuid().ToString("N"));
            string firstLease = (await a.Call(b.Self, lease, null, token)).Value!;
            string secondLease = (await third.Call(b.Self, lease, null, token)).Value!;
            await Reject(() => third.Call(b.Self, new("commit", firstLease), null, token),
                "a different paired PC cannot finish another sender's checkpoint");
            await third.Call(b.Self, lease with { Op = "discard" }, null, token);
            await Reject(() => third.Call(b.Self, new("commit", secondLease), null, token),
                "discard invalidates only its own checkpoint lease");
            string renewed = (await a.Call(b.Self, lease, null, token)).Value!;
            await Reject(() => a.Call(b.Self, new("commit", firstLease), null, token),
                "superseded sender handle cannot commit");
            await a.Call(b.Self, new("commit", renewed), null, token);
            Check(File.Exists(Path.Combine(output, "lease.bin")), "same token on a second PC cannot discard the first sender's upload");
            Check(a.Paired.Select(x => x.Name).Distinct().Count() == a.Paired.Count(), "duplicate names have distinct display labels");
            var relay = new TransferPlan { From = b.Self.Id, To = third.Self.Id, Folder = targetDir, Paths = [left] };
            await transfer.Run(relay, b.Self, third.Self, journal, token);
            Check(b.Self.Name == third.Self.Name && File.ReadAllText(right) == "one", "three loopback identities relay to the selected same-name peer");
            var revokedTarget = root.CreateSubdirectory("unpair-running").FullName;
            var activeJob = new TransferPlan { To = b.Self.Id, Folder = revokedTarget, Paths = [path] };
            int revoked = 0;
            try
            {
                await transfer.Run(activeJob, null, b.Self, journal, token, _ =>
                {
                    if (Interlocked.Exchange(ref revoked, 1) == 0) b.Pair(a.Self, false);
                });
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException or System.Net.Sockets.SocketException) { }
            Check(revoked == 1 && !activeJob.Finished && File.Exists(path) && !File.Exists(Path.Combine(revokedTarget, "large.bin")),
                "unpair mid-transfer retains original and prevents final rename");
            Check(!b.Connections.Options(a.Self.Id).Clipboard && b.Connections.Latest(a.Self.Id, "handoff") == null, "unpair clears clipboard trust and handoff");
            await Reject(() => a.Call(b.Self, list, null, token), "revoked device refused");
            return 0;
        }
        catch (Exception ex) { File.AppendAllText(log, ex.ToString()); return 20; }
        finally { root.Delete(true); }
    }
}
