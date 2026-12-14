$ErrorActionPreference = 'Stop'
$stage = Join-Path $PSScriptRoot ('bin\interop-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $stage
foreach ($name in 'FileHost.cs','LanService.cs') {
    $old = git -C $PSScriptRoot show "v0.5.0:$name"
    if ($LASTEXITCODE) { throw 'Fetch the v0.5.0 tag to run the compatibility test.' }
    $old.Replace('namespace ResDock;', 'namespace Legacy;') | Set-Content -Encoding utf8 -LiteralPath (Join-Path $stage "Old$name")
}
foreach ($name in 'FileHost.cs','LanService.cs','TransferEngine.cs','TransferPlan.cs','VerifiedMove.cs','Checkpoints.cs','Connections.cs','SmartSearch.cs','Health.cs','FileWorkspace.cs') {
    $path = Join-Path $PSScriptRoot $name
    if ($name -eq 'FileWorkspace.cs') {
        # Keep just the metadata types referenced by SmartSearch in the console fixture.
        $content = Get-Content -Raw -LiteralPath $path
        $content = $content.Substring($content.IndexOf('internal record FileLabel'))
        $content = $content.Substring(0, $content.IndexOf('internal sealed partial class FileSession'))
        ('using System.Text.Json; namespace ResDock; internal record LocationRef(); internal record FolderPlacement();' + $content) | Set-Content -LiteralPath (Join-Path $stage $name)
    } else { Copy-Item -LiteralPath $path -Destination $stage }
}
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <OutputType>Exe</OutputType>
    <DisableWinExeOutputInference>true</DisableWinExeOutputInference>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath (Join-Path $stage 'Interop.csproj')
@'
global using System.IO;
using ResDock;
using System.Security.Cryptography;
var root = Directory.CreateTempSubdirectory("ResDock-interop-");
try
{
    using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var ct = timer.Token;
    using var a = new LanService(root.CreateSubdirectory("new").FullName);
    using var b = new Legacy.LanService(root.CreateSubdirectory("old").FullName);
    var old = new Peer(b.Self.Id, b.Self.Name, b.Self.Address, b.Self.Port, b.Self.Seen);
    var modern = new Legacy.Peer(a.Self.Id, a.Self.Name, a.Self.Address, a.Self.Port, a.Self.Seen);
    a.Pair(old, true);
    b.Pair(modern, true);
    using var files = new Transfers(() => a);
    using var previous = new Legacy.Transfers(() => b);
    var journal = new TransferJournal(root.CreateSubdirectory("jobs").FullName);
    string data = Path.Combine(root.FullName, "fixture.bin");
    File.WriteAllBytes(data, RandomNumberGenerator.GetBytes(FileHost.Chunk * 4 + 13));
    var hash = SHA256.HashData(File.ReadAllBytes(data));
    if (await files.SupportsCheckpoints(old, ct)) throw new Exception("Wrong protocol");
    foreach (var direction in new[] { "new-to-old", "new-from-old", "old-to-new", "old-from-new" })
    {
        var target = root.CreateSubdirectory(direction).FullName;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (direction.StartsWith("new"))
        {
            var from = direction == "new-from-old" ? old : null;
            var to = from == null ? old : null;
            var job = new TransferPlan { From = from?.Id, To = to?.Id, Paths = [data], Folder = target, LimitMiB = 0 };
            await files.Run(job, from, to, journal, ct);
        }
        else if (direction == "old-to-new") await previous.Copy(null, data, modern, target, _ => {}, ct);
        else await previous.Copy(modern, data, null, target, _ => {}, ct);
        clock.Stop();
        if (!SHA256.HashData(File.ReadAllBytes(Path.Combine(target, "fixture.bin"))).SequenceEqual(hash))
            throw new Exception(direction);
        Console.WriteLine($"PASS {direction} SHA256 · {clock.ElapsedMilliseconds} ms");
    }
}
finally { root.Delete(true); }
'@ | Set-Content -Encoding utf8 -LiteralPath (Join-Path $stage 'Program.cs')
dotnet run --project (Join-Path $stage 'Interop.csproj') -c Release
if ($LASTEXITCODE) { throw 'Legacy compatibility test failed' }
