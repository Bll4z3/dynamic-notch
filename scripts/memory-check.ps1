# Memory check (docs/OPTIMISATION.md): runs the app's scripted `--perf-memory` pass and reports memory at fixed points:
# at rest, after every page, after ten copied screenshots, and closed again.
#   .\scripts\memory-check.ps1 -Exe <path to a built DynamicNotch.exe> [-Repeat 2] [-Out report.txt]
#
# Notes
# - The notch is single-instance: close any running Dynamic Notch first (this script never stops one it didn't start).
# - Dev builds share the real settings.json: it is backed up before and restored after every run.
# - Compare Release builds only (Debug holds more and runs slower).
# - "Private" is RAM only this app uses (Task Manager's Memory column). "Graphics" is the GPU's share; on integrated
#   graphics it is ordinary RAM and partly overlaps Private, so the two must not be added up.
param(
    [Parameter(Mandatory)] [string]$Exe,
    [int]$Repeat = 1,
    [string[]]$Extra = @(),
    [int]$TimeoutSeconds = 260,
    [string]$Out = (Join-Path $env:TEMP ("memory-check-{0:yyyyMMdd-HHmmss}.txt" -f (Get-Date)))
)
$ErrorActionPreference = 'Stop'
$data = Join-Path $env:LOCALAPPDATA 'DynamicNotch'
$settingsPath = Join-Path $data 'settings.json'
$perfPath = Join-Path $data 'perf.log'
if (-not (Test-Path -LiteralPath $Exe)) { throw "No exe at $Exe" }
if (Get-Process DynamicNotch -ErrorAction SilentlyContinue) {
    throw "Dynamic Notch is already running. Close it first (the notch is single-instance); this script never stops it for you."
}

function Read-Tail([string]$path, [long]$from) {
    if (-not (Test-Path $path)) { return '' }
    $fs = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
    try { $fs.Seek($from, 'Begin') | Out-Null; return (New-Object IO.StreamReader($fs, [Text.Encoding]::UTF8)).ReadToEnd() } finally { $fs.Dispose() }
}

function Read-Memory([int]$id) {
    $p = Get-Process -Id $id
    $instance = (Get-Counter '\Process(dynamicnotch*)\ID Process').CounterSamples | Where-Object CookedValue -eq $id | Select-Object -First 1 -ExpandProperty InstanceName
    $private = (Get-Counter "\Process($instance)\Working Set - Private").CounterSamples[0].CookedValue
    $gpu = 0.0
    try { (Get-Counter "\GPU Process Memory(pid_$($id)_*)\Shared Usage" -ErrorAction Stop).CounterSamples | ForEach-Object { $gpu += $_.CookedValue } } catch { }
    [pscustomobject]@{ Private = $private / 1MB; Committed = $p.PrivateMemorySize64 / 1MB; Total = $p.WorkingSet64 / 1MB; Graphics = $gpu / 1MB }
}

$backup = Join-Path $env:TEMP ("memory-check-settings-{0:yyyyMMddHHmmss}.json" -f (Get-Date))
Copy-Item -LiteralPath $settingsPath -Destination $backup
$rows = New-Object System.Collections.Generic.List[object]
$steps = New-Object System.Collections.Generic.List[string]
try {
    for ($r = 1; $r -le $Repeat; $r++) {
        $start = if (Test-Path $perfPath) { (Get-Item $perfPath).Length } else { 0 }
        $argList = @('--perf-memory', '--keep-visible') + $Extra
        Write-Host "[run $r/$Repeat] $($argList -join ' ')"
        $p = Start-Process -FilePath $Exe -ArgumentList $argList -PassThru
        $until = (Get-Date).AddSeconds($TimeoutSeconds)
        $seen = @{}
        while ((Get-Date) -lt $until -and -not $p.HasExited) {
            $text = Read-Tail $perfPath $start
            foreach ($m in [regex]::Matches($text, 'MEM-POINT (\w+)')) {
                $name = $m.Groups[1].Value
                if ($seen[$name]) { continue }
                $seen[$name] = $true
                $mem = Read-Memory $p.Id
                $rows.Add([pscustomobject]@{ Run = $r; Point = $name; Private = $mem.Private; Committed = $mem.Committed; Total = $mem.Total; Graphics = $mem.Graphics })
                Write-Host ("  {0,-8} private {1,6:0} MB" -f $name, $mem.Private)
            }
            if ($text -match 'MEM-DONE') { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }   # only the process this script started
        Start-Sleep -Seconds 1
        if ($r -eq 1) { foreach ($m in [regex]::Matches((Read-Tail $perfPath $start), 'MEM (?!-)([^\r\n]+)')) { $steps.Add($m.Groups[1].Value) } }
        Copy-Item -LiteralPath $backup -Destination $settingsPath -Force
    }
}
finally {
    Copy-Item -LiteralPath $backup -Destination $settingsPath -Force
}

$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("Memory check  $(Get-Date -Format s)  exe=$Exe  repeat=$Repeat")
$lines.Add(('{0,-10} {1,10} {2,10} {3,10} {4,10}   (MB, mean of runs)' -f 'Point', 'Private', 'Committed', 'Total', 'Graphics'))
foreach ($name in 'start', 'pages', 'images', 'closed') {
    $at = @($rows | Where-Object Point -eq $name)
    if ($at.Count -eq 0) { $lines.Add("$name  not reached"); continue }
    $mean = { param($prop) ($at | Measure-Object -Property $prop -Average).Average }
    $lines.Add(('{0,-10} {1,10:0} {2,10:0} {3,10:0} {4,10:0}' -f $name, (& $mean 'Private'), (& $mean 'Committed'), (& $mean 'Total'), (& $mean 'Graphics')))
}
$lines.Add('')
$lines.Add('Steps (first run):')
$steps | ForEach-Object { $lines.Add("  $_") }
$lines | Set-Content -LiteralPath $Out -Encoding utf8
$lines | ForEach-Object { Write-Host $_ }
Write-Host "Report: $Out"
