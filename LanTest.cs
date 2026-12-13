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
            await a.Call(b.Self, new("rename", there, "moved.bin"), null, token);
            Check(File.Exists(Path.Combine(output, "moved.bin")), "rename");
            await a.Call(b.Self, new("delete", Path.Combine(output, "moved.bin")), null, token);
            Check(!File.Exists(Path.Combine(output, "moved.bin")), "delete");
            using var again = new LanService(aDir);
            Check(again.Self.Id == a.Self.Id && again.Trusted(b.Self), "identity and peers survive reload");
            b.Pair(a.Self, false);
            await Reject(() => a.Call(b.Self, list, null, token), "revoked device refused");
            return 0;
        }
        catch (Exception ex) { File.AppendAllText(log, ex.ToString()); return 20; }
        finally { root.Delete(true); }
    }
}
