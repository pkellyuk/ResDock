using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ResDock;

internal sealed record SyncPair(string PeerId, string LocalRoot, string RemoteRoot, bool BothWays);
internal sealed record SyncItem(FileEntry Entry, string Hash);
internal sealed record SyncChange(string Relative, string Action, SyncItem? Local, SyncItem? Remote)
{
    public override string ToString() => $"{Action}     ·     {Relative}";
}

internal sealed class FolderSync(Transfers files, Peer device, SyncPair pair, string directory)
{
    readonly Dictionary<string, string> baseline = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> history = [];
    readonly List<SyncChange> changes = [];
    string State => Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{pair.PeerId}|{pair.LocalRoot.ToUpperInvariant()}|{pair.RemoteRoot.ToUpperInvariant()}|{pair.BothWays}"))) + ".sync");
    internal IReadOnlyList<string> History => history;
    internal IReadOnlyList<SyncChange> Changes => changes;

    sealed record Record(SyncPair Pair, Dictionary<string, string> Baseline, string[] History);
    static Record Read(string path) => JsonSerializer.Deserialize<Record>(ProtectedData.Unprotect(
        File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser)) ?? throw new IOException("Invalid sync history.");
    internal static IEnumerable<SyncPair> Saved(string directory, string id)
    {
        if (!Directory.Exists(directory)) yield break;
        foreach (var path in Directory.EnumerateFiles(directory, "*.sync"))
        {
            Record state;
            try { state = Read(path); }
            catch (Exception) { continue; }
            if (state.Pair.PeerId == id) yield return state.Pair;
        }
    }
    void Persist()
    {
        Directory.CreateDirectory(directory);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Record(pair, baseline, history.TakeLast(150).ToArray()));
        File.WriteAllBytes(State + ".tmp", ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
        File.Move(State + ".tmp", State, true);
    }

    async Task<string> Hash(Peer? peer, FileEntry file, CancellationToken ct)
    {
        if (file.Folder) return "directory";
        List<string> hashes = [];
        for (long offset = 0; offset < file.Length; offset += FileHost.Chunk)
            hashes.Add((await files.Request(peer, new("digest", file.FullPath, Length: file.Length, Offset: offset), ct)).Value!);
        if ((await files.Request(peer, new("info", file.FullPath), ct)).Items!.Single() != file)
            throw new IOException($"File changed while scanning · {file.Name}");
        return FileHost.Fingerprint(hashes);
    }

    async Task<Dictionary<string, SyncItem>> Scan(Peer? peer, string root, CancellationToken ct)
    {
        var entries = new Dictionary<string, SyncItem>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.TryDequeue(out string? path))
        {
            ct.ThrowIfCancellationRequested();
            var listing = await files.Request(peer, new("list", path), ct);
            foreach (var file in listing.Items!)
            {
                var name = FileHost.Leaf(file.Name);
                if (!Path.Combine(path, name).Equals(file.FullPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unexpected folder response.");
                if (name.Contains(".resdock-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                var relative = Path.GetRelativePath(root, file.FullPath);
                if (Path.IsPathRooted(relative) || relative.StartsWith("..\\") || relative == "..") throw new IOException("Invalid relative path.");
                if (file.Folder) queue.Enqueue(file.FullPath);
                entries.Add(relative, new(file, await Hash(peer, file, ct)));
            }
        }
        return entries;
    }

    internal static string Decide(string? previous, string? local, string? remote, bool both)
    {
        if (local == remote) return "Same";
        if (local == "directory" && remote != null || remote == "directory" && local != null) return "Conflict";
        if (previous == null)
        {
            if (remote == null) return "Send";
            if (local == null) return both ? "Receive" : "Keep on peer";
            return "Conflict";
        }
        if (previous == remote && local != null) return "Send";
        if (previous == local && remote != null && both) return "Receive";
        if (local == null && remote == previous) return "Deleted here";
        if (remote == null && local == previous) return both ? "Deleted on peer" : "Send";
        return "Conflict";
    }

    internal async Task Preview(CancellationToken ct)
    {
        if (device.Id != pair.PeerId || !await files.SupportsCheckpoints(device, ct))
            throw new IOException("Both PCs must support verified transfers.");
        if (!Path.IsPathFullyQualified(pair.LocalRoot) || !Path.IsPathFullyQualified(pair.RemoteRoot) ||
            Path.GetDirectoryName(pair.LocalRoot) == null || Path.GetDirectoryName(pair.RemoteRoot) == null)
            throw new IOException("Choose a folder within a drive on each PC.");
        baseline.Clear();
        history.Clear();
        changes.Clear();
        if (File.Exists(State))
        {
            var record = Read(State);
            foreach (var entry in record.Baseline) baseline[entry.Key] = entry.Value;
            history.AddRange(record.History);
        }
        var local = await Scan(null, pair.LocalRoot, ct);
        var remote = await Scan(device, pair.RemoteRoot, ct);
        foreach (var key in local.Keys.Union(remote.Keys, StringComparer.OrdinalIgnoreCase)
            .Union(baseline.Keys.ToArray(), StringComparer.OrdinalIgnoreCase).OrderBy(k => k.Length))
        {
            var a = local.GetValueOrDefault(key);
            var b = remote.GetValueOrDefault(key);
            var op = Decide(baseline.GetValueOrDefault(key), a?.Hash, b?.Hash, pair.BothWays);
            if (op == "Same")
            {
                if (a != null) baseline[key] = a.Hash;
                else baseline.Remove(key);
            }
            else changes.Add(new(key, op, a, b));
        }
    }

    internal void RestoreMissing(SyncChange selected)
    {
        if (!changes.Contains(selected) || selected.Action is not ("Deleted here" or "Deleted on peer"))
            throw new IOException("Choose a deleted item with an unchanged surviving copy.");
        // Restore missing parents, never replace an intervening conflict.
        var path = selected.Relative;
        var restore = changes.Where(c => c.Relative.Equals(path, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(c.Relative + "\\", StringComparison.OrdinalIgnoreCase) ||
            c.Relative.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
        if (restore.Any(c => c.Action != selected.Action))
            throw new IOException("Review conflicting changes in this folder first.");
        foreach (var change in restore)
            changes[changes.IndexOf(change)] = change with { Action = change.Local == null ? "Receive" : "Send" };
    }

    internal async Task Apply(Func<TransferPlan, Task> queue, CancellationToken ct, Action<string>? report = null)
    {
        if (pair.PeerId != device.Id) throw new IOException("Pairing changed.");
        var blocked = new List<string>();
        foreach (var change in changes.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (blocked.Any(p => change.Relative.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))) continue;
            if (change.Action is not ("Send" or "Receive"))
            {
                blocked.Add(change.Relative);
                history.Add($"{DateTime.Now:g}  ·  {change}");
                continue;
            }
            bool send = change.Action == "Send";
            var source = (send ? change.Local : change.Remote)!;
            var target = send ? change.Remote : change.Local;
            var from = send ? null : device;
            var to = send ? device : null;
            var destination = Path.Combine(send ? pair.RemoteRoot : pair.LocalRoot, change.Relative);
            var parent = Path.GetDirectoryName(destination)!;
            report?.Invoke(change.ToString());
            if (source.Entry.Folder)
            {
                await files.Request(to, new("folder", parent, source.Entry.Name), ct);
            }
            else
            {
                if (await Hash(from, source.Entry, ct) != source.Hash ||
                    (target != null && await Hash(to, target.Entry, ct) != target.Hash))
                    throw new IOException("Contents changed. Preview again.");
                var plan = new TransferPlan
                {
                    From = from?.Id, To = to?.Id, FromName = from?.Name ?? "This PC", ToName = to?.Name ?? "This PC",
                    Folder = parent, Paths = [source.Entry.FullPath], Planned = true, Total = source.Entry.Length,
                    Conflict = target == null ? Conflict.KeepBoth : Conflict.Replace,
                    Parts = [new TransferPart { Source = source.Entry, Folder = parent, Prepared = true, Replace = target?.Entry,
                        ExpectedSource = source.Hash, ExpectedTarget = target?.Hash }]
                };
                await queue(plan);
                if (!plan.Finished || !string.Equals(plan.Parts[0].Result, destination, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Destination changed. Preview again before continuing.");
            }
            baseline[change.Relative] = source.Hash;
            changes.Remove(change);
            history.Add($"{DateTime.Now:g}  ·  {change}");
            Persist();
        }
        Persist();
    }
}
