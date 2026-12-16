using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace ResDock;

internal record FileEntry(string FullPath, bool Folder, long Length, long Modified)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long Capacity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long Free { get; init; }
    public string Name => Path.GetFileName(FullPath) is { Length: > 0 } name ? name : FullPath;
    public string Detail => Folder ? "Folder" : Length < 1024 ? $"{Length} B" : Length < 1048576 ?
        $"{Length / 1024d:N1} KB" : $"{Length / 1048576d:N1} MB";
}
internal record FileRequest(string Op, string Path, string? Name = null, long Length = 0,
    long Offset = 0, int Size = 0, long Modified = 0, string? Token = null, string? Hash = null, FileEntry? Existing = null, bool Pages = false);
internal record FileReply(FileEntry[]? Items = null, string? Value = null, string? Error = null, bool More = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FolderSize? Size { get; init; }
    [JsonIgnore] public byte[]? Data { get; set; }

    // Keep each JSON frame small on both TLS and component pipes. The consumer
    // publishes one complete snapshot, so a cancelled listing cannot look empty.
    internal IEnumerable<FileReply> Frames()
    {
        if (Items is not { Length: > 0 } items) { yield return this; yield break; }
        for (int start = 0; start < items.Length;)
        {
            int end = start, chars = 0;
            while (end < items.Length && end - start < 2048 && chars < 256 * 1024)
                chars += items[end++].FullPath.Length;
            yield return this with { Items = start == 0 && end == items.Length ? items : items[start..end], More = end < items.Length };
            start = end;
        }
    }

    internal async Task<FileReply> Assemble(Func<Task<FileReply>> readNext, CancellationToken ct)
    {
        if (!More) return this;
        var rows = new List<FileEntry>();
        var page = this;
        long chars = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (page.Error != null || page.Items is not { Length: > 0 and <= 2048 } batch ||
                rows.Count + batch.Length > 500000) throw new IOException("Invalid or oversized folder listing.");
            foreach (var item in batch)
            {
                if (item?.FullPath == null || (chars += item.FullPath.Length) > 64000000)
                    throw new IOException("Invalid or oversized folder path.");
            }
            rows.AddRange(batch);
            if (!page.More) return this with { Items = rows.ToArray(), More = false };
            page = await readNext().ConfigureAwait(false);
        }
    }
}

internal sealed partial class FileHost : IDisposable
{
    internal const int Chunk = 8 * 1024 * 1024;
    readonly ConcurrentDictionary<(string, string), Upload> uploads = new();
    readonly Timer cleanup;
    bool disposed;
    public FileHost() => cleanup = new Timer(_ =>
    {
        foreach (var (key, upload) in uploads)
            if (Environment.TickCount64 - upload.Active > 300000 && uploads.TryRemove(key, out var stale)) stale.Dispose();
    }, null, 60000, 60000);

    internal static bool LocalDrive(DriveInfo d) => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady;
    internal static string Leaf(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith('.') || name.EndsWith(' ') || System.Text.RegularExpressions.Regex.IsMatch(name,
                @"^(CON|NUL|PRN|AUX|COM[0-9]|LPT[0-9])($|\.)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new IOException("Invalid local file name.");
        return name;
    }

    internal static string Local(string raw)
    {
        if (raw.Length < 3 || !char.IsAsciiLetter(raw[0]) || raw[1] != ':' || raw[2] != '\\' ||
            raw.AsSpan(2).Contains(':') || raw.Contains('/')) throw new IOException("Only local drive paths are supported.");
        var root = raw[..3];
        if (!LocalDrive(new DriveInfo(root))) throw new IOException("Choose a local drive.");
        var path = root;
        foreach (var part in raw[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            path = Path.Combine(path, Leaf(part));
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Links, junctions and cloud placeholders are not shared.");
        }
        return path;
    }

    internal static string MakeFolder(string parent, string name)
    {
        var folder = Path.Combine(Local(parent), Leaf(name));
        if (Path.Exists(folder)) throw new IOException("That name already exists.");
        Directory.CreateDirectory(folder);
        return folder;
    }

    internal static FileEntry Info(string path)
    {
        if (!Path.Exists(path)) throw new IOException("The source is no longer available.");
        var info = new FileInfo(path);
        bool folder = info.Attributes.HasFlag(FileAttributes.Directory);
        return new(path, folder, folder ? 0 : info.Length, info.LastWriteTimeUtc.Ticks);
    }
    internal static FileEntry[] List(string folder, bool copying = false, CancellationToken token = default)
    {
        if (folder == "") return DriveInfo.GetDrives().Where(LocalDrive).Select(DriveEntry).ToArray();
        var items = new List<FileEntry>();
        foreach (var file in new DirectoryInfo(Local(folder)).EnumerateFileSystemInfos())
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (copying) throw new IOException("Folder contains a link or a cloud placeholder: " + file.Name);
                    continue;
                }
                if ((!copying && (file.Attributes & (FileAttributes.System | FileAttributes.Hidden)) != 0) ||
                    (file.Name.StartsWith(".resdock-", StringComparison.OrdinalIgnoreCase) && file.Name.EndsWith(".part"))) continue;
                items.Add(new(file.FullName, file is DirectoryInfo, file is FileInfo f ? f.Length : 0, file.LastWriteTimeUtc.Ticks));
            }
            catch (Exception e) when (!copying && e is IOException or UnauthorizedAccessException) { }
        }
        return items.OrderByDescending(f => f.Folder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal async Task<(FileReply, byte[]?)> Execute(string id, FileRequest r, Stream input, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ct.ThrowIfCancellationRequested();
        if (r.Size < 0 || r.Size > Chunk || r.Offset < 0 || r.Length < 0) throw new IOException("Invalid file range.");
        var key = (id, r.Path);
        if (r.Op == "storage")
            return (new(DriveInfo.GetDrives().Where(LocalDrive).Select(d => new FileEntry(d.Name, true, d.AvailableFreeSpace, 0)).ToArray()), null);
        if (r.Op == "capabilities") return (new(Value: "checkpoint-v1"), null);
        if (r.Op is "stage" or "check" or "park" or "discard" or "commit" or "digest" or "removeVerified" or "verify")
            return (await Checkpoint(id, r, ct), null);
        if (r.Op == "part")
        {
            if (!uploads.TryGetValue(key, out var upload)) throw new IOException("Upload expired.");
            var buffer = new byte[r.Size];
            await input.ReadExactlyAsync(buffer, ct);
            await upload.Write(buffer, r.Offset, ct, r.Hash);
            return (new(), null);
        }
        if (r.Op is "finish" or "cancel")
        {
            if (!uploads.TryRemove(key, out var upload)) throw new IOException("Upload expired.");
            using (upload) return (new(Value: r.Op == "finish" ? upload.Finish() : null), null);
        }
        if (r.Op == "inbox")
        {
            string folder = Local(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            foreach (var part in new[] { "Downloads", "ResDock" })
            {
                folder = Path.Combine(folder, part);
                Directory.CreateDirectory(folder);
                Local(folder);
            }
            return (new(Value: folder), null);
        }
        if (r.Op == "search") return (new(SmartSearch.Search(r.Path, r.Name ?? "", ct)), null);
        if (r.Op is "list" or "contents") return (new(List(r.Path, r.Op == "contents", ct)), null);
        var path = Local(r.Path);
        switch (r.Op)
        {
            case "folder-size": return (new() { Size = MeasureFolder(path, ct) }, null);
            case "info": return (new([Info(path)]), null);
            case "read":
                var file = Info(path);
                if (file.Modified != r.Modified || file.Length != r.Length || r.Offset > r.Length - r.Size)
                    throw new IOException("Source changed during transfer.");
                var bytes = new byte[r.Size];
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true))
                {
                    stream.Position = r.Offset;
                    await stream.ReadExactlyAsync(bytes, ct);
                }
                return (new(), bytes);
            case "begin":
                var token = Guid.NewGuid().ToString("N");
                var next = new Upload(path, Leaf(r.Name!), r.Length, token);
                if (!uploads.TryAdd((id, token), next) || disposed)
                {
                    next.Dispose();
                    throw new IOException("Cannot start upload.");
                }
                return (new(Value: token), null);
            case "folder":
                return (new(Value: MakeFolder(path, r.Name!)), null);
            case "rename":
                var dest = Path.Combine(Path.GetDirectoryName(path) ?? throw new IOException("Cannot rename a drive."), Leaf(r.Name!));
                if (Directory.Exists(path)) Directory.Move(path, dest); else File.Move(path, dest);
                return (new(), null);
            case "removeEmpty":
                if (Path.GetDirectoryName(path) == null || !Directory.Exists(path))
                    throw new IOException("The original folder is no longer present.");
                // Directory.Delete cannot fall back to deleting a replacement file.
                Directory.Delete(path, false);
                return (new(Value: "removed"), null);
            case "delete":
                if (Path.GetDirectoryName(path) == null) throw new IOException("Cannot delete a drive.");
                if (Directory.Exists(path)) Directory.Delete(path, false); else File.Delete(path);
                return (new(), null);
            default: throw new IOException("Unsupported file operation.");
        }
    }

    sealed partial class Upload : IDisposable
    {
        readonly FileStream stream;
        readonly string temp, target;
        readonly long length;
        readonly ConcurrentDictionary<long, bool> chunks = new();
        internal long Active = Environment.TickCount64;
        internal Upload(string folder, string name, long length, string token, bool durable = false)
        {
            target = Path.Combine(folder, name);
            temp = Path.Combine(folder, ".resdock-" + token + ".part");
            this.length = length;
            keep = durable;
            bool resume = durable && File.Exists(temp);
            if (resume) Local(temp);
            stream = new FileStream(temp, resume ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.RandomAccess);
            if (stream.Length > length) { stream.Dispose(); throw new IOException("Invalid partial file length."); }
        }
        internal async Task Write(byte[] bytes, long offset, CancellationToken ct, string? hash)
        {
            if (offset % Chunk != 0 || offset >= length || bytes.Length != Math.Min(Chunk, length - offset) ||
                !chunks.TryAdd(offset, false)) throw new IOException("Invalid chunk.");
            Active = Environment.TickCount64;
            await RandomAccess.WriteAsync(stream.SafeFileHandle, bytes, offset, ct);
            if (keep && (hash == null || !await Verify(offset, hash, ct))) throw new IOException("Chunk verification failed.");
            chunks[offset] = true;
        }
        internal string Finish(FileEntry? replace = null)
        {
            if (chunks.Count != length / Chunk + (length % Chunk == 0 ? 0 : 1) || chunks.Values.Any(v => !v))
                throw new IOException("Incomplete transfer.");
            stream.Flush(true);
            stream.Dispose();
            if (replace != null)
            {
                if (Info(Local(target)) != replace || replace.Folder) throw new IOException("Destination changed before replacement.");
                File.Replace(temp, target, target + ".resdock-" + Guid.NewGuid().ToString("N") + ".bak");
                return target;
            }
            string dest = target;
            for (int i = 2; Path.Exists(dest); i++)
                dest = Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)} ({i}){Path.GetExtension(target)}");
            File.Move(temp, dest);
            return dest;
        }
        public void Dispose()
        {
            stream.Dispose();
            if (keep) return;
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
    internal void Revoke(string id)
    {
        foreach (var key in uploads.Keys)
            if (key.Item1 == id && uploads.TryRemove(key, out var part)) part.Dispose();
    }
    public void Dispose()
    {
        disposed = true;
        cleanup.Dispose();
        foreach (var key in uploads.Keys)
            if (uploads.TryRemove(key, out var item)) item.Dispose();
    }
}

internal sealed partial class Transfers(Func<LanService?> service) : IDisposable
{
    readonly FileHost local = new();
    internal Task<FileReply> Request(Peer? peer, FileRequest request, CancellationToken ct = default, byte[]? data = null)
    {
        if (peer != null) return (service() ?? throw new IOException("Sharing is off.")).Call(peer, request, data, ct);
        return Task.Run(async () =>
        {
            using var input = new MemoryStream(data ?? []);
            var (reply, output) = await local.Execute("local", request, input, ct);
            reply.Data = output;
            return reply;
        }, ct);
    }

    internal async Task Copy(Peer? source, string path, Peer? destination, string folder, Action<string> status, CancellationToken ct)
    {
        var item = (await Request(source, new("info", path), ct).ConfigureAwait(false)).Items!.Single();
        if (item.Folder)
        {
            if (Path.GetDirectoryName(path) == null) throw new IOException("Choose folders inside the drive.");
            if (source?.Id == destination?.Id && (folder + "\\").StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Cannot copy a folder into itself.");
            var children = (await Request(source, new("contents", path), ct).ConfigureAwait(false)).Items!;
            var sub = (await Request(destination, new("folder", folder, item.Name), ct).ConfigureAwait(false)).Value!;
            foreach (var child in children)
                await Copy(source, child.FullPath, destination, sub, status, ct).ConfigureAwait(false);
            return;
        }
        long total = item.Length, done = 0;
        string key = (await Request(destination, new("begin", folder, item.Name, total), ct).ConfigureAwait(false)).Value!;
        try
        {
            int count = checked((int)((total + FileHost.Chunk - 1) / FileHost.Chunk));
            await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (i, token) =>
                {
                    long pos = (long)i * FileHost.Chunk;
                    int size = (int)Math.Min(total - pos, FileHost.Chunk);
                    var part = await Request(source, new("read", path, Length: total, Offset: pos, Size: size, Modified: item.Modified), token);
                    await Request(destination, new("part", key, Offset: pos, Size: size), token, part.Data);
                    status($"{item.Name}   {Interlocked.Add(ref done, size) * 100 / total}%");
                }).ConfigureAwait(false);
            await Request(destination, new("finish", key), ct).ConfigureAwait(false);
        }
        catch
        {
            try { await Request(destination, new("cancel", key)); } catch { /* Host also expires abandoned uploads. */ }
            throw;
        }
    }
    public void Dispose() => local.Dispose();
}
