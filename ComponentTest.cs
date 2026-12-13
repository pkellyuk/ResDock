using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace ResDock;

internal static partial class ComponentTest
{
    sealed class Fixture : IAsyncDisposable
    {
        internal readonly ComponentPipe Pipe;
        internal readonly Process Process;
        readonly Channel<ComponentMessage> inbox = Channel.CreateUnbounded<ComponentMessage>();
        internal Fixture(string role, string? root = null)
        {
            (Pipe, Process) = ComponentPipe.Launch(role, root);
            _ = Task.Run(() => Pipe.Pump(Process.Id, m => inbox.Writer.TryWrite(m), () => inbox.Writer.TryComplete()));
        }
        internal async Task<ComponentMessage> Next(string op)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (true)
            {
                var m = await inbox.Reader.ReadAsync(timeout.Token);
                if (m.Op == "error") throw new IOException(m.Error);
                if (m.Op == op) return m;
            }
        }
        public async ValueTask DisposeAsync()
        {
            Pipe.Dispose();
            await Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Process.Dispose();
        }
    }

    internal static async Task<int> Run()
    {
        var root = Directory.CreateTempSubdirectory("ResDock-component-");
        string log = Path.Combine(Path.GetTempPath(), "ResDock-component-test.txt");
        File.WriteAllText(log, "");
        void Check(bool pass, string label)
        {
            File.AppendAllText(log, $"{(pass ? "PASS" : "FAIL")} {label}\n");
            if (!pass) throw new IOException(label);
        }
        try
        {
            var drag = new RemoteDrag();
            var id = Guid.NewGuid();
            drag.Begin(new("drag", Source: "paired", Paths: ["sample"], Id: id));
            drag.End(id);
            Check(drag.Take(new("drop", Path: "folder", Id: Guid.NewGuid())) == null &&
                  drag.Take(new("drop", Path: "folder", Id: id)) is { Source: "paired", Paths: ["sample"] } &&
                  drag.Take(new("drop", Path: "folder", Id: id)) == null, "cross-process drop accepts only the current token once");
            var options = new DockOptions(LanSharing: true, Theme: "Glass");
            var store = root.CreateSubdirectory("client").FullName;
            var destination = root.CreateSubdirectory("destination").FullName;
            using var remote = new LanService(root.CreateSubdirectory("remote").FullName);
            using (var client = new LanService(store))
            {
                remote.Pair(client.Self, true);
                client.Pair(remote.Self, true);
            }
            await using var worker = new Fixture("transfer", store);
            worker.Pipe.Send(new("configure", Options: options));
            var peers = (await worker.Next("devices")).Devices!;
            Check(peers.Single().Id == remote.Self.Id, "isolated transfer owner loaded pairing");
            await using var files = new Fixture("files", store);
            files.Pipe.Send(new("configure", Options: options, Devices: peers));
            files.Pipe.Send(new("browse", Path: destination, Source: remote.Self.Id));
            var request = await files.Next("request");
            worker.Pipe.Send(request);
            var reply = await worker.Next("reply");
            Check(reply.Id == request.Id && reply.Reply?.Items?.Length == 0, "Files lists paired folder through worker");
            var delayed = new List<ComponentMessage> { reply };
            for (int i = 0; i < 3; i++)
            {
                files.Pipe.Send(new("test-tab", Source: remote.Self.Id, Path: destination));
                worker.Pipe.Send(await files.Next("request"));
                delayed.Add(await worker.Next("reply"));
            }
            string localPane = root.CreateSubdirectory("active-local").FullName;
            File.WriteAllText(Path.Combine(localPane, "keep.txt"), "untouched");
            files.Pipe.Send(new("test-tab", Path: localPane));
            foreach (var late in delayed.AsEnumerable().Reverse()) files.Pipe.Send(late);
            await Task.Delay(350);
            files.Pipe.Send(new("check-list"));
            var active = await files.Next("listing");
            Check(active.Path == localPane && active.Source == null && active.Target == "1",
                "reverse-order paired responses leave the selected local tab intact");
            files.Pipe.Send(new("test-save"));
            await files.Next("saved");
            files.Pipe.Send(new("theme", Options: options with { GlassTransparency = 95 }));
            files.Pipe.Send(new("ping"));
            Check((await files.Next("pong")).Path == "1", "Files responds after Glass preview");
            string path = Path.Combine(root.FullName, "payload.bin");
            byte[] data = RandomNumberGenerator.GetBytes(FileHost.Chunk * 5 + 31);
            await File.WriteAllBytesAsync(path, data);
            worker.Pipe.Send(new("copy", Path: destination, Target: remote.Self.Id, Paths: [path], Id: Guid.NewGuid()));
            await worker.Next("copying");
            files.Process.Kill();
            await files.Process.WaitForExitAsync();
            await worker.Next("refresh");
            Check(SHA256.HashData(File.ReadAllBytes(Path.Combine(destination, "payload.bin"))).SequenceEqual(SHA256.HashData(data)),
                "multi-chunk copy survives Files process loss");
            var file = FileHost.Info(Path.Combine(destination, "payload.bin"));
            worker.Pipe.Send(new("request", Id: Guid.NewGuid(), Source: remote.Self.Id, Target: "files",
                Request: new("read", file.FullPath, Length: file.Length, Size: 4096, Modified: file.Modified)));
            var preview = await worker.Next("reply");
            Check(preview.Target == "files" && preview.Preview?.SequenceEqual(data.Take(4096)) == true,
                "bounded remote preview returns to requesting process");
            await using (var replacement = new Fixture("files", store))
            {
                replacement.Pipe.Send(new("configure", Options: options, Devices: []));
                replacement.Pipe.Send(new("browse", Path: destination));
                replacement.Pipe.Send(new("ping"));
                Check((await replacement.Next("pong")).Path == "1", "new Files process opens local folder");
                replacement.Pipe.Send(new("test-restore"));
                var workspace = await replacement.Next("restored");
                Check(workspace.Paths?.SequenceEqual([destination, localPane]) == true &&
                    workspace.Error?.Contains(remote.Self.Name) == true, "real Files restart restores local tabs and identifies offline devices");
                replacement.Pipe.Dispose();
                await replacement.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(7));
                Check(replacement.Process.ExitCode == 0, "Files stops cleanly on dock disconnect");
            }
            worker.Pipe.Send(new("configure", Options: new()));
            Check((await worker.Next("devices")).Devices?.Length == 0, "sharing disabled");
            worker.Pipe.Dispose();
            await worker.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(7));
            Check(worker.Process.ExitCode == 0, "worker stops cleanly on dock disconnect");

            var restartDir = root.CreateSubdirectory("restart").FullName;
            var recovered = Path.Combine(restartDir, "payload.bin");
            var journal = new TransferJournal(Path.Combine(store, "jobs"));
            var copyId = Guid.NewGuid();
            await using (var crash = new Fixture("transfer", store))
            {
                crash.Pipe.Send(new("configure", Options: options));
                await crash.Next("devices");
                crash.Pipe.Send(new("test-throttle"));
                crash.Pipe.Send(new("copy", Path: restartDir, Target: remote.Self.Id, Paths: [path], Id: copyId));
                await crash.Next("copying");
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed < TimeSpan.FromSeconds(12) &&
                    journal.Load().SingleOrDefault(j => j.Id == copyId)?.Parts.FirstOrDefault()?.Hashes.Count is null or 0)
                    await Task.Delay(75);
                crash.Process.Kill();
                await crash.Process.WaitForExitAsync();
            }
            var saved = journal.Load().Single(j => j.Id == copyId);
            Check(!saved.Finished && saved.Parts.Single().Hashes.Count > 0 && !File.Exists(recovered),
                "worker killed with durable chunks and no premature destination");
            await using (var retry = new Fixture("transfer", store))
            {
                retry.Pipe.Send(new("configure", Options: options));
                await retry.Next("devices");
                retry.Pipe.Send(new("test-resume", Id: copyId));
                await retry.Next("refresh");
                retry.Pipe.Send(new("test-result", Id: copyId));
                var result = await retry.Next("job-result");
                if (result.Target != "Finished") throw new IOException(result.Error);
                Check(long.Parse(result.Path!) >= FileHost.Chunk && !Directory.EnumerateFiles(restartDir, "*.part").Any() &&
                    SHA256.HashData(File.ReadAllBytes(recovered)).SequenceEqual(SHA256.HashData(data)),
                    "restart after real worker termination immediately reuses chunks and matches SHA-256");
            }
            return 0;
        }
        catch (Exception ex) { File.AppendAllText(log, ex.ToString()); return 24; }
        finally { root.Delete(true); }
    }
}
