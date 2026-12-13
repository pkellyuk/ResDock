using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace ResDock;

internal sealed partial class FileHost
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint create, uint flags, nint template);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref int data, int length);

    internal static string Fingerprint(IEnumerable<string> hashes)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var hash in hashes) digest.AppendData(Convert.FromHexString(hash));
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    // The same handle excludes writes and renames from first read to disposition.
    // No path-based delete follows the verification.
    static async Task<FileReply> VerifyFile(string path, FileRequest request, CancellationToken ct)
    {
        bool remove = request.Op == "removeVerified";
        using var handle = CreateFileW(path, 0x80000000u | (remove ? 0x10000u : 0u), 1, 0, 3, 0x40200000, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        using var file = new FileStream(handle, FileAccess.Read, 4096, true);
        if (file.Length != request.Length || (remove && File.GetLastWriteTimeUtc(handle).Ticks != request.Modified))
            throw new IOException("File changed. The source has been retained.");
        var hashes = new List<string>();
        for (long offset = 0; offset < file.Length; offset += Chunk)
            hashes.Add(await Digest(file, offset, ct));
        if (Fingerprint(hashes) != request.Hash) throw new IOException("Content verification failed. The source has been retained.");
        ct.ThrowIfCancellationRequested();
        if (remove)
        {
            int discard = 1;
            if (!SetFileInformationByHandle(handle, 4, ref discard, sizeof(int)))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        return new(Value: "verified");
    }
}

internal sealed partial class Transfers
{
    async Task CompleteMove(TransferPlan job, Peer? source, Peer? destination, TransferJournal journal, CancellationToken token)
    {
        foreach (var part in job.Parts.Where(p => !p.Removed))
        {
            if (part.Source.Folder)
            {
                if (!part.Complete || part.Skipped || part.Result == null ||
                    (await Request(destination, new("info", part.Result), token)).Items is not [{ Folder: true }])
                    throw new IOException("The destination folder is missing. Source retained.");
                continue;
            }
            if (!part.Complete || part.Skipped || part.Result == null || part.Proof == null)
                throw new IOException("Not all files were copied. Source retained.");
            job.Current = "Verifying " + part.Source.Name;
            var result = await Request(destination, new("verify", part.Result, Length: part.Source.Length, Hash: part.Proof), token);
            if (result.Value != "verified") throw new IOException("Destination verification failed. Source retained.");
        }
        foreach (var part in job.Parts.AsEnumerable().Reverse().Where(p => !p.Removed))
        {
            token.ThrowIfCancellationRequested();
            var item = part.Source;
            if (part.Skipped || !part.Complete) throw new IOException("Source retained.");
            if (item.Folder)
            {
                if ((await Request(destination, new("info", part.Result!), token)).Items is not [{ Folder: true }])
                    throw new IOException("Destination folder changed. Source folder retained.");
                if ((await Request(source, new("removeEmpty", item.FullPath), token)).Value != "removed")
                    throw new IOException("Source folder cleanup was not confirmed.");
            }
            else
            {
                var verified = await Request(destination, new("verify", part.Result!, Length: item.Length, Hash: part.Proof), token);
                if (verified.Value != "verified") throw new IOException("Destination changed. Source retained.");
                await Request(source, new("removeVerified", item.FullPath, Length: item.Length, Modified: item.Modified, Hash: part.Proof), token);
            }
            part.Removed = true;
            journal.Save(job);
        }
    }
}
