using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace ResDock;

internal enum Conflict { KeepBoth, Skip, Replace, Merge }

internal sealed class TransferPart
{
    public required FileEntry Source { get; init; }
    public required string Folder { get; set; }
    public int Parent { get; init; } = -1;
    public string Token { get; init; } = Guid.NewGuid().ToString("N");
    public ConcurrentDictionary<long, string> Hashes { get; init; } = new();
    public bool Complete { get; set; }
    public bool Skipped { get; set; }
    public string? Result { get; set; }
    public FileEntry? Replace { get; set; }
    public bool Removed { get; set; }
    public string? ExpectedSource { get; init; }
    public string? ExpectedTarget { get; init; }
    public string? Proof { get; set; }
    public bool Prepared { get; set; }
    public bool Staged { get; set; }
    internal FileRequest Stage(string op) => new(op, Folder, Source.Name, Source.Length, Token: Token);
}

internal sealed class TransferPlan
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string? From { get; init; }
    public string? To { get; init; }
    public string FromName { get; init; } = "This PC";
    public string ToName { get; init; } = "This PC";
    public required string[] Paths { get; init; }
    public string? Folder { get; set; }
    public Conflict Conflict { get; set; }
    public List<TransferPart> Parts { get; init; } = [];
    public bool Move { get; init; }
    public bool Planned { get; set; }
    public bool Finished { get; set; }
    public long Total { get; set; }
    public long Done;
    public long Reused;
    public string Current = "";
    public int LimitMiB;
    public string Label => (Move ? "Move · " : "") + (Paths.Length == 1 ? Path.GetFileName(Paths[0]) : $"{Paths.Length} items");
    public string Route => $"{FromName} → {(From != null && To != null ? "this PC → " : "")}{ToName}  ·  {Folder ?? "Inbox"}";
}

// The journal lives on the initiating computer. It never persists certificates,
// target addresses or file contents. Jobs must resolve current pairings again.
internal sealed class TransferJournal(string directory)
{
    string Name(Guid id) => Path.Combine(directory, id.ToString("N") + ".job");
    internal void Save(TransferPlan job)
    {
        lock (job)
        {
            Directory.CreateDirectory(directory);
            var path = Name(job.Id);
            var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(job), null, DataProtectionScope.CurrentUser);
            using (var file = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            File.Move(path + ".tmp", path, true);
        }
    }
    internal void Remove(TransferPlan job) { lock (job) File.Delete(Name(job.Id)); }
    internal IEnumerable<TransferPlan> Load()
    {
        if (!Directory.Exists(directory)) yield break;
        foreach (var path in Directory.EnumerateFiles(directory, "*.job").OrderBy(File.GetLastWriteTimeUtc))
        {
            TransferPlan? plan;
            try
            {
                var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                plan = JsonSerializer.Deserialize<TransferPlan>(bytes);
            }
            catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
            { Health.Log("transfer", "unreadable checkpoint"); continue; }
            if (plan != null && path == Name(plan.Id)) yield return plan;
        }
    }
}
