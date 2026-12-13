# Read-only sampler for an interactive Windows 11 acceptance run.
[CmdletBinding()]
param(
    [ValidateRange(1, 86400)][int] $DurationSeconds = 28800,
    [ValidateRange(1, 3600)][int] $IntervalSeconds = 60,
    [string] $OutputFile = (Join-Path $env:TEMP ("ResDock-soak-" + [guid]::NewGuid().ToString('N') + ".csv"))
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
if (Test-Path -LiteralPath $OutputFile) { throw 'Choose a new CSV filename.' }
$session = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
$start = [DateTime]::UtcNow
$end = $start.AddSeconds($DurationSeconds)
$previous = @{}
$written = $false
$exportOptions = @{}
if ($PSVersionTable.PSVersion.Major -lt 6) { $exportOptions.NoTypeInformation = $true }
Write-Output "Recording ResDock in this session to $OutputFile"
do {
    $now = [DateTime]::UtcNow
    $screens = [System.Windows.Forms.Screen]::AllScreens.Count
    $current = @{}
    $samples = foreach ($entry in Get-CimInstance Win32_Process -Filter "Name='ResDock.exe' AND SessionId=$session") {
        $role = 'dock'
        if ($entry.CommandLine -match '--component-v1\s+(desktop|files|transfer)\b') { $role = $Matches[1] }
        elseif ($entry.CommandLine -match '--(desktop|taskbar)-helper') { $role = $Matches[1] + '-guard' }
        elseif ($entry.CommandLine -match '--[\w-]+-test|--smoke') { $role = 'test' }
        $key = "$($entry.ProcessId)-$($entry.CreationDate.Ticks)"
        $cpu = ([double]$entry.KernelModeTime + [double]$entry.UserModeTime) / 10000000
        $last = $previous[$key]
        $current[$key] = @{ At = $now; CPU = $cpu }
        $interval = if ($last) { ($now - $last.At).TotalSeconds } else { 0 }
        [pscustomobject]@{
            Utc = $now.ToString('o')
            Role = $role
            ProcessId = $entry.ProcessId
            Displays = $screens
            IntervalSeconds = [math]::Round($interval, 2)
            CorePercent = if ($interval -gt 0) { [math]::Round(100 * ($cpu - $last.CPU) / $interval, 3) }
            WorkingMiB = [math]::Round([double]$entry.WorkingSetSize / 1MB, 2)
            PrivateMiB = [math]::Round([double]$entry.PrivatePageCount / 1MB, 2)
            Handles = $entry.HandleCount
            Threads = $entry.ThreadCount
        }
    }
    if (!$samples) {
        if (!$written) { throw 'Start the build under test before recording.' }
        Write-Output 'No ResDock process remains. Recording stopped early.'
        break
    }
    if ($written) { $samples | Export-Csv -LiteralPath $OutputFile -Append -Encoding utf8 @exportOptions }
    else { $samples | Export-Csv -LiteralPath $OutputFile -NoClobber -Encoding utf8 @exportOptions }
    $written = $true
    $previous = $current
    if ($now -ge $end) { break }
    $delay = [math]::Min($IntervalSeconds * 1000, ($end - [DateTime]::UtcNow).TotalMilliseconds)
    if ($delay -gt 0) { Start-Sleep -Milliseconds ([int]$delay) }
} while ($true)
Write-Output "Recording ended after $([math]::Round(([DateTime]::UtcNow - $start).TotalSeconds)) seconds."
