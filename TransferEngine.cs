using System.Security.Cryptography;

namespace ResDock;

internal sealed partial class Transfers
{
    // v0.5 validates the empty probe path before dispatching unknown operations.
    internal static bool LegacyProbe(Exception error) => error is IOException &&
        error.Message is "Unsupported file operation." or "Only local drive paths are supported.";

    internal async Task<bool> SupportsCheckpoints(Peer? target, CancellationToken token)
    {
        if (target == null) return true;
        try { return (await Request(target, new("capabilities", ""), token)).Value == "checkpoint-v1"; }
        catch (IOException ex) when (LegacyProbe(ex)) { return false; }
    }

    async Task Plan(TransferPlan job, Peer? source, Peer? destination, CancellationToken ct)
    {
        job.Folder ??= (await Request(destination, new("inbox", ""), ct)).Value!;
        job.Parts.Clear();
        job.Total = 0;
        async Task Visit(FileEntry item, int parent)
        {
            ct.ThrowIfCancellationRequested();
            FileHost.Leaf(item.Name);
            if (parent == -1 && item.Folder && source?.Id == destination?.Id &&
                (job.Folder.TrimEnd('\\') + "\\").StartsWith(item.FullPath.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Cannot copy a folder into itself.");
            int index = job.Parts.Count;
            job.Parts.Add(new() { Source = item, Parent = parent, Folder = job.Folder });
            if (!item.Folder) { job.Total = checked(job.Total + item.Length); return; }
            var children = (await Request(source, new("contents", item.FullPath), ct)).Items!;
            foreach (var child in children)
            {
                if (!string.Equals(Path.GetDirectoryName(child.FullPath), item.FullPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unexpected child path.");
                await Visit(child, index);
            }
        }
        foreach (var path in job.Paths)
        {
            if (Path.GetDirectoryName(path) == null) throw new IOException("Select items inside a drive.");
            var item = (await Request(source, new("info", path), ct)).Items!.Single();
            if (!string.Equals(item.FullPath, Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected source path.");
            await Visit(item, -1);
        }
        job.Planned = true;
    }

    async Task Prepare(TransferPlan job, TransferPart part, Peer? destination, CancellationToken ct)
    {
        if (part.Parent >= 0)
        {
            var parent = job.Parts[part.Parent];
            if (parent.Skipped) { part.Complete = part.Skipped = true; return; }
            part.Folder = parent.Result!;
        }
        var item = part.Source;
        var name = item.Name;
        if (item.Folder || job.Conflict != Conflict.KeepBoth)
        {
            var children = (await Request(destination, new("list", part.Folder), ct)).Items!;
            var existing = children.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                if (job.Conflict == Conflict.Skip) { part.Complete = part.Skipped = true; return; }
                if (item.Folder && existing.Folder && job.Conflict == Conflict.Merge)
                {
                    part.Result = existing.FullPath;
                    part.Complete = true;
                    return;
                }
                if (item.Folder)
                {
                    int n = 2;
                    while (children.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        name = $"{item.Name} ({n++})";
                }
                else if (!existing.Folder && job.Conflict == Conflict.Replace)
                {
                    if (job.From == job.To && item.FullPath.Equals(existing.FullPath, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Cannot replace the source file.");
                    part.Replace = existing;
                }
            }
        }
        if (item.Folder)
        {
            part.Result = (await Request(destination, new("folder", part.Folder, name), ct)).Value!;
            part.Complete = true;
        }
        part.Prepared = true;
    }

    internal async Task Run(TransferPlan job, Peer? source, Peer? destination, TransferJournal journal,
        CancellationToken token, Action<long>? progress = null)
    {
        if (job.From != source?.Id || job.To != destination?.Id) throw new IOException("Select the original paired devices.");
        var durable = await SupportsCheckpoints(destination, token);
        bool checkResumeSource = job.Parts.Any(p => !p.Hashes.IsEmpty) && await SupportsCheckpoints(source, token);
        if (job.Move && (!durable || job.Conflict != Conflict.KeepBoth || !await SupportsCheckpoints(source, token)))
            throw new IOException("Move requires verified transfer support on both PCs. Use Copy instead.");
        if (!durable && (job.Conflict == Conflict.Replace || job.Parts.Any(p => p.Staged)))
            throw new IOException("This receiver needs an update to support resume or replace.");
        if (!job.Planned) await Plan(job, source, destination, token);
        job.Done = job.Parts.Where(p => p.Complete).Sum(p => p.Source.Length);
        job.Reused = 0;
        journal.Save(job);
        long saved = Environment.TickCount64, scheduled = saved;
        object throttle = new();
        async Task Limit(int size, CancellationToken ct)
        {
            int rate = Volatile.Read(ref job.LimitMiB);
            if (rate <= 0) return;
            long delay;
            lock (throttle)
            {
                var now = Environment.TickCount64;
                scheduled = Math.Max(scheduled, now) + size * 1000L / (rate * 1048576L);
                delay = scheduled - now;
            }
            if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay), ct);
        }
        void Save(bool force = false)
        {
            var now = Environment.TickCount64;
            if (!force && now - Interlocked.Read(ref saved) < 1200) return;
            Interlocked.Exchange(ref saved, now);
            journal.Save(job);
        }

        try
        {
            foreach (var part in job.Parts)
            {
                token.ThrowIfCancellationRequested();
                if (part.Complete) continue;
                var item = part.Source;
                job.Current = item.Name;
                if (!part.Prepared) await Prepare(job, part, destination, token);
                if (part.Complete) { job.Done += item.Length; Save(item.Folder); continue; }
                async Task CheckSource()
                {
                    var info = (await Request(source, new("info", item.FullPath), token)).Items!.Single();
                    if (info != item) throw new IOException("Source changed. Cancel this job and start a new copy.");
                }
                await CheckSource();
                if (!durable)
                {
                    job.Current = item.Name + " · compatibility copy";
                    await Copy(source, item.FullPath, destination, part.Folder, _ => { }, token);
                    job.Done += item.Length;
                    part.Complete = true;
                    Save();
                    continue;
                }
                part.Staged = true;
                Save();
                string handle = (await Request(destination, part.Stage("stage"), token)).Value!;
                try
                {
                    int count = checked((int)((item.Length + FileHost.Chunk - 1) / FileHost.Chunk));
                    await Parallel.ForEachAsync(Enumerable.Range(0, count),
                        new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (i, ct) =>
                    {
                        long offset = (long)i * FileHost.Chunk;
                        int size = (int)Math.Min(FileHost.Chunk, item.Length - offset);
                        if (part.Hashes.TryGetValue(offset, out var existing) &&
                            (await Request(destination, new("check", handle, Offset: offset, Hash: existing), ct)).Value == "ok")
                        {
                            if (checkResumeSource && (await Request(source, new("digest", item.FullPath, Length: item.Length, Offset: offset), ct)).Value != existing)
                                throw new IOException("Source data changed since the checkpoint. Start a new copy.");
                            Interlocked.Add(ref job.Reused, size);
                        }
                        else
                        {
                            await Limit(size, ct);
                            var data = (await Request(source, new("read", item.FullPath, Length: item.Length,
                                Offset: offset, Size: size, Modified: item.Modified), ct)).Data!;
                            string hash = Convert.ToHexString(SHA256.HashData(data));
                            await Request(destination, new("part", handle, Offset: offset, Size: size, Hash: hash), ct, data);
                            part.Hashes[offset] = hash;
                        }
                        progress?.Invoke(Interlocked.Add(ref job.Done, size));
                        Save();
                    }).ConfigureAwait(false);
                    await CheckSource();
                    token.ThrowIfCancellationRequested();
                    if (part.ExpectedSource != null &&
                        FileHost.Fingerprint(part.Hashes.OrderBy(kv => kv.Key).Select(kv => kv.Value)) != part.ExpectedSource)
                        throw new IOException("Source changed since preview. Preview again.");
                    if (part.ExpectedTarget != null && part.Replace is { } target)
                    {
                        var proof = await Request(destination, new("verify", target.FullPath, Length: target.Length,
                            Hash: part.ExpectedTarget), token);
                        if (proof.Value != "verified") throw new IOException("Destination changed since preview.");
                    }
                    // A commit already issued must return before we acknowledge a pause.
                    part.Result = (await Request(destination, new("commit", handle, Existing: part.Replace))).Value;
                    part.Complete = true;
                    part.Staged = false;
                    if (job.Move) part.Proof = FileHost.Fingerprint(part.Hashes.OrderBy(kv => kv.Key).Select(kv => kv.Value));
                    part.Hashes.Clear();
                    Save();
                }
                catch
                {
                    try
                    {
                        using var release = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        await Request(destination, new("park", handle), release.Token);
                    }
                    catch { /* An unreachable receiver expires the handle and preserves the partial. */ }
                    throw;
                }
            }
            if (job.Move) await CompleteMove(job, source, destination, journal, token);
            job.Finished = true;
        }
        finally { Save(true); }
    }

    internal async Task Discard(TransferPlan plan, Peer? destination, CancellationToken ct)
    {
        if (plan.To != destination?.Id) throw new IOException("Original receiver required.");
        foreach (var part in plan.Parts.Where(p => p.Staged && !p.Complete))
            await Request(destination, part.Stage("discard"), ct);
    }
}
