using System.Security.Cryptography;
using System.Text;

namespace ResDock;

internal sealed partial class FileHost
{
    readonly object stageGate = new();

    // Reopen a partial only for the same peer, random job key, destination
    // leaf and length. No caller-supplied partial filename is accepted.
    static string PartialKey(string owner, FileRequest request)
    {
        if (!Guid.TryParseExact(request.Token, "N", out var token)) throw new IOException("Invalid transfer token.");
        var bytes = Encoding.UTF8.GetBytes($"{owner}|{token:N}|{Leaf(request.Name!)}|{request.Length}");
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    async Task<FileReply> Checkpoint(string id, FileRequest request, CancellationToken ct)
    {
        var key = (id, request.Path);
        if (request.Op == "check")
        {
            if (!uploads.TryGetValue(key, out var upload)) throw new IOException("Upload expired.");
            return new(Value: await upload.Verify(request.Offset, request.Hash!, ct) ? "ok" : "missing");
        }
        if (request.Op is "park" or "commit")
        {
            if (!uploads.TryRemove(key, out var upload)) throw new IOException("Upload expired.");
            using (upload)
            {
                if (request.Op == "park") return new();
                ct.ThrowIfCancellationRequested();
                return new(Value: upload.Finish(request.Existing));
            }
        }
        var path = Local(request.Path);
        if (request.Op is "verify" or "removeVerified") return await VerifyFile(path, request, ct);
        if (request.Op == "digest")
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
            if (file.Length != request.Length || request.Offset >= file.Length || request.Offset % Chunk != 0)
                throw new IOException("File changed.");
            return new(Value: await Digest(file, request.Offset, ct));
        }
        var part = PartialKey(id, request);
        if (request.Op is not ("stage" or "discard")) throw new IOException("Unsupported transfer operation.");
        var temp = Path.Combine(path, ".resdock-" + part + ".part");
        lock (stageGate)
        {
            ct.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed, this);
            // A dead sender cannot park its upload. Only a new request from
            // the same identity for this exact checkpoint can retire the handle.
            foreach (var (activeKey, active) in uploads)
            {
                if (activeKey.Item1 != id || !active.OwnsPartial(temp)) continue;
                if (uploads.TryRemove(activeKey, out var orphan)) orphan.Dispose();
            }
            if (request.Op == "discard")
            {
                if (File.Exists(temp)) File.Delete(Local(temp));
                return new();
            }
            var session = Guid.NewGuid().ToString("N");
            var next = new Upload(path, Leaf(request.Name!), request.Length, part, true);
            if (!uploads.TryAdd((id, session), next))
            {
                next.Dispose();
                throw new IOException("Cannot stage this file.");
            }
            if (disposed || ct.IsCancellationRequested)
            {
                if (uploads.TryRemove((id, session), out var cancelled)) cancelled.Dispose();
                ct.ThrowIfCancellationRequested();
                throw new ObjectDisposedException(nameof(FileHost));
            }
            return new(Value: session);
        }
    }

    static async Task<string> Digest(FileStream file, long offset, CancellationToken ct)
    {
        int count = (int)Math.Min(Chunk, file.Length - offset);
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = await RandomAccess.ReadAsync(file.SafeFileHandle, buffer.AsMemory(read), offset + read, ct);
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        return Convert.ToHexString(SHA256.HashData(buffer));
    }

    sealed partial class Upload
    {
        readonly bool keep;
        internal bool OwnsPartial(string path) => keep && string.Equals(temp, path, StringComparison.OrdinalIgnoreCase);
        internal async Task<bool> Verify(long offset, string hash, CancellationToken ct)
        {
            if (!keep || offset % Chunk != 0 || offset >= length) return false;
            Active = Environment.TickCount64;
            if (stream.Length < offset + Math.Min(Chunk, length - offset)) return false;
            if (await Digest(stream, offset, ct) != hash) return false;
            chunks[offset] = true;
            return true;
        }
    }
}
