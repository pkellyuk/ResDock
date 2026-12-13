using System.Globalization;
using System.Text.RegularExpressions;

namespace ResDock;

internal sealed class SmartSearch
{
    readonly List<Func<FileEntry, bool>> rules = [];
    internal readonly string? Machine;
    internal readonly string Words;
    internal readonly bool Content;
    internal SmartSearch(string input, IReadOnlyDictionary<string, FileLabel>? labels = null, IReadOnlyDictionary<string, string>? content = null)
    {
        var words = new List<string>();
        foreach (Match match in Regex.Matches(input, """(?:[^\s"]+|"[^"]*")+""", RegexOptions.NonBacktracking))
        {
            var value = match.Value.Replace("\"", "");
            var pair = value.Split(':', 2);
            var arg = pair.Length > 1 ? pair[1] : "";
            if (arg.Length > 0)
            {
                switch (pair[0].ToLowerInvariant())
                {
                    case "pc": case "device": Machine = arg; continue;
                    case "type":
                        rules.Add(f => arg.Equals("folder", StringComparison.OrdinalIgnoreCase) ? f.Folder :
                            !f.Folder && (arg.Equals("file", StringComparison.OrdinalIgnoreCase) ||
                                Path.GetExtension(f.Name).TrimStart('.').Equals(arg.TrimStart('.'), StringComparison.OrdinalIgnoreCase)));
                        continue;
                    case "size":
                        if (Regex.Match(arg, @"^([<>]?)(\d{1,12})([KMG]?)B?$", RegexOptions.IgnoreCase) is { Success: true } size)
                        {
                            var n = long.Parse(size.Groups[2].Value) * (size.Groups[3].Value.ToUpperInvariant() switch
                                { "K" => 1024d, "M" => 1048576d, "G" => 1073741824d, _ => 1 });
                            rules.Add(f => !f.Folder && (size.Groups[1].Value == "<" ? f.Length < n : f.Length >= n));
                            continue;
                        }
                        break;
                    case "date":
                        if (arg == "today" || DateTime.TryParseExact(arg, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                        {
                            var day = arg == "today" ? DateTime.Today : DateTime.ParseExact(arg, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                            rules.Add(f => f.Modified >= day.ToUniversalTime().Ticks && f.Modified < day.AddDays(1).ToUniversalTime().Ticks);
                            continue;
                        }
                        break;
                    case "content":
                        Content = true;
                        rules.Add(f => content?.GetValueOrDefault(f.FullPath)?.Contains(arg, StringComparison.OrdinalIgnoreCase) == true);
                        continue;
                    case "tag":
                        rules.Add(f => labels?.GetValueOrDefault("local|" + f.FullPath.ToUpperInvariant())?.Tag
                            .Contains(arg, StringComparison.OrdinalIgnoreCase) == true);
                        continue;
                }
            }
            words.Add(value);
            rules.Add(f => f.Name.Contains(value, StringComparison.OrdinalIgnoreCase));
        }
        Words = string.Join(" ", words);
    }
    internal bool Matches(FileEntry file) => rules.All(rule => rule(file));
    internal int Score(string name) => name.Equals(Words, StringComparison.OrdinalIgnoreCase) ? 0 :
        name.StartsWith(Words, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
    internal static string[] Roots() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
    }.Where(r => r.Length > 2 && char.IsAsciiLetter(r[0])).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static IEnumerable<FileEntry> Walk(IEnumerable<string> roots, CancellationToken ct, int limit = 30000)
    {
        var pending = new Queue<string>(roots);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out var current))
        {
            ct.ThrowIfCancellationRequested();
            if (!visited.Add(current)) continue;
            FileEntry[] contents;
            try { contents = FileHost.List(current, token: ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { continue; }
            foreach (var item in contents)
            {
                ct.ThrowIfCancellationRequested();
                yield return item;
                if (--limit == 0) yield break;
                if (item.Folder) pending.Enqueue(item.FullPath);
            }
        }
    }
    internal FileEntry[] Find(IEnumerable<FileEntry> files, int limit = 100) =>
        files.Where(Matches).OrderBy(f => Score(f.Name)).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Take(limit).ToArray();

    internal static FileEntry[] Search(string root, string text, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 350) return [];
        var query = new SmartSearch(text, text.Contains("tag:", StringComparison.OrdinalIgnoreCase) ? FilesLibrary.Load().Labels : null);
        return query.Find(Walk(root.Length > 0 ? [FileHost.Local(root)] : Roots(), token));
    }
}
