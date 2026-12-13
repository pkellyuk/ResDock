using System.Diagnostics;

namespace ResDock;

internal static partial class ComponentTest
{
    internal static async Task<int> LargeFolder()
    {
        const int count = 100000;
        var root = Directory.CreateTempSubdirectory("ResDock-large-");
        string log = Path.Combine(Path.GetTempPath(), "ResDock-large-folder-test.txt");
        File.WriteAllText(log, "Creating 100,000 files\n");
        try
        {
            var path = root.CreateSubdirectory("listing").FullName;
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                using var file = new FileStream(Path.Combine(path, $"fixture-{i:D6}-{new string('a', 75)}.txt"),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None);
            });
            File.AppendAllText(log, "Fixture ready\n");
            var store = root.CreateSubdirectory("test").FullName;
            using var remote = new LanService(root.CreateSubdirectory("peer").FullName);
            using (var local = new LanService(store))
            {
                remote.Pair(local.Self, true);
                local.Pair(remote.Self, true);
            }
            var options = new DockOptions(LanSharing: true);
            await using var worker = new Fixture("transfer", store);
            worker.Pipe.Send(new("configure", Options: options));
            var peers = (await worker.Next("devices")).Devices!;
            await using var files = new Fixture("files", store);
            files.Pipe.Send(new("configure", Options: options, Devices: peers));
            files.Pipe.Send(new("browse", Path: path, Source: remote.Self.Id));
            var request = await files.Next("request");
            var clock = Stopwatch.StartNew();
            worker.Pipe.Send(request);
            var reply = await worker.Next("reply");
            if (reply.Id != request.Id || reply.Reply?.Items is not { Length: count } rows ||
                rows.Select(r => r.FullPath).Distinct().Count() != count)
                throw new IOException(reply.Reply?.Error ?? "Incomplete listing.");
            File.AppendAllText(log, $"PASS {count:N0} unique rows over TLS and worker pipe in {clock.ElapsedMilliseconds} ms\n");
            files.Pipe.Send(reply);
            while (clock.Elapsed < TimeSpan.FromSeconds(30))
            {
                files.Pipe.Send(new("check-list"));
                var result = await files.Next("listing");
                if (result.Path != path || result.Source != remote.Self.Id) throw new IOException("Device or folder changed.");
                if (result.Target == count.ToString())
                {
                    File.AppendAllText(log, $"PASS Files displays {count:N0} items on the correct device after {clock.ElapsedMilliseconds} ms\n");
                    return 0;
                }
                if (result.Error != "Loading…") throw new IOException(result.Error);
                await Task.Delay(80);
            }
            throw new TimeoutException("Listing did not reach the Files pane.");
        }
        catch (Exception ex) { File.AppendAllText(log, ex.ToString()); return 26; }
        finally { root.Delete(true); }
    }
}
