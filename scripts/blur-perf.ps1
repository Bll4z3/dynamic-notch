# Motion-blur perf A/B (docs/BLUR-PLAN.md): runs the app's scripted `--perf-all` pass several times per blur mode and
# compares frame gaps (perf.log) and GPU 3D use (Windows' own GPU counters) for the app and for dwm.
#   .\scripts\blur-perf.ps1 -Exe <path to a built DynamicNotch.exe>
#   .\scripts\blur-perf.ps1 -Exe <exe> -Modes off,strong -Repeat 3 -Extra '--anim-slow','0.5'
#   .\scripts\blur-perf.ps1 -Exe <exe> -LowPower      performance mode: expects no blur layer at all
#
# Notes
# - The notch is single-instance: close any running Dynamic Notch first (this script never stops one it didn't start).
# - Dev builds share the real settings.json: it is backed up before and restored after every run.
# - PerfOverlay/PerfLog count UI-thread frames; blur cost is on the compositor/GPU, hence the GPU counters too.
# - Single dropped frames move around from run to run (an A/A run with no blur at all shows them), so each mode runs
#   -Repeat times and the verdict uses medians:
#   FAIL when a trace's median p95 is more than 1 ms worse, or it has more gaps over 34 ms than the baseline by more
#   than two per run (the A/A noise measured on 2026-12-10 with no blur layer at all: up to 3 extra over 2 runs).
#   GPU during the runs is reported.
param(
    [Parameter(Mandatory)] [string]$Exe,
    [string[]]$Modes = @('off', 'strong'),
    [string[]]$Extra = @(),
    [int]$Repeat = 2,
    [int]$Seconds = 90,
    [switch]$LowPower,
    [string]$Out = (Join-Path $env:TEMP ("blur-perf-{0:yyyyMMdd-HHmmss}.txt" -f (Get-Date)))
)
$ErrorActionPreference = 'Stop'
$data = Join-Path $env:LOCALAPPDATA 'DynamicNotch'
$settingsPath = Join-Path $data 'settings.json'
$perfPath = Join-Path $data 'perf.log'
$blurLog = Join-Path $data 'logs\blur.log'
if (-not (Test-Path -LiteralPath $Exe)) { throw "No exe at $Exe" }
if (Get-Process DynamicNotch -ErrorAction SilentlyContinue) {
    throw "Dynamic Notch is already running. Close it first (the notch is single-instance); this script never stops it for you."
}

function Read-Tail([string]$path, [long]$from) {
    if (-not (Test-Path $path)) { return '' }
    $fs = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
    try { $fs.Seek($from, 'Begin') | Out-Null; return (New-Object IO.StreamReader($fs, [Text.Encoding]::UTF8)).ReadToEnd() } finally { $fs.Dispose() }
}

function Read-Traces([string]$text) {
    # Each trace: "[hh:mm:ss] Name", marker lines, then "  frames: N, mean X ms, p95 Y ms, max Z ms, >25 ms: D".
    $traces = [ordered]@{}
    $name = $null; $gaps34 = 0
    foreach ($line in $text -split "`r?`n") {
        if ($line -match '^\[\d\d:\d\d:\d\d\] (.+)$') { $name = $Matches[1]; $gaps34 = 0; continue }
        if ($line -match '!! frame gap') { $gaps34++; continue }
        if ($name -and $line -match 'frames: (\d+), mean ([\d.]+) ms, p95 ([\d.]+) ms, max ([\d.]+) ms, >25 ms: (\d+)') {
            $key = $name; $i = 2
            while ($traces.Contains($key)) { $key = "$name #$i"; $i++ }
            $traces[$key] = [pscustomobject]@{ P95 = [double]$Matches[3]; Max = [double]$Matches[4]; Over34 = $gaps34 }
        }
    }
    return $traces
}

function Median([double[]]$xs) {
    if (-not $xs -or $xs.Count -eq 0) { return [double]::NaN }
    $s = $xs | Sort-Object
    if ($s.Count % 2) { return $s[[int][math]::Floor($s.Count / 2)] }
    return ($s[$s.Count / 2 - 1] + $s[$s.Count / 2]) / 2
}

function Stats($samples) {
    if (-not $samples -or $samples.Count -eq 0) { return 'n/a' }
    $m = $samples | Measure-Object -Average -Maximum
    '{0:0.0}% (max {1:0.0}%)' -f $m.Average, $m.Maximum
}

$backup = Join-Path $env:TEMP ("blur-perf-settings-{0:yyyyMMddHHmmss}.json" -f (Get-Date))
Copy-Item -LiteralPath $settingsPath -Destination $backup
$runs = @{}
foreach ($mode in $Modes) { $runs[$mode] = New-Object System.Collections.Generic.List[object] }
try {
    for ($r = 1; $r -le $Repeat; $r++) {
        foreach ($mode in $Modes) {   # interleaved, so slow drift (thermals, background work) hits every mode alike
            $perfStart = if (Test-Path $perfPath) { (Get-Item $perfPath).Length } else { 0 }
            $blurStart = if (Test-Path $blurLog) { (Get-Item $blurLog).Length } else { 0 }
            $argList = @('--perf-all', '--keep-visible', '--blur', $mode, '--blur-debug') + $Extra
            if ($LowPower) { $argList += @('--low-power') }
            Write-Host "[$mode run $r/$Repeat] $($argList -join ' ')"
            $p = Start-Process -FilePath $Exe -ArgumentList $argList -PassThru
            Start-Sleep -Seconds 3
            $dwm = (Get-Process dwm -ErrorAction SilentlyContinue | Select-Object -First 1).Id
            $app = New-Object System.Collections.Generic.List[double]
            $dw = New-Object System.Collections.Generic.List[double]
            $until = (Get-Date).AddSeconds($Seconds)
            while ((Get-Date) -lt $until -and -not $p.HasExited) {
                try {
                    $set = Get-Counter -Counter "\GPU Engine(pid_$($p.Id)_*engtype_3D)\Utilization Percentage", "\GPU Engine(pid_$($dwm)_*engtype_3D)\Utilization Percentage" -ErrorAction Stop
                    $a = 0.0; $d = 0.0
                    foreach ($s in $set.CounterSamples) { if ($s.InstanceName -like "pid_$($p.Id)_*") { $a += $s.CookedValue } else { $d += $s.CookedValue } }
                    $app.Add($a); $dw.Add($d)
                } catch { Start-Sleep -Milliseconds 900 }
            }
            if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }   # only the process this script started
            Start-Sleep -Seconds 1
            $shows = ([regex]::Matches((Read-Tail $blurLog $blurStart), ' show ')).Count
            $runs[$mode].Add([pscustomobject]@{ Traces = (Read-Traces (Read-Tail $perfPath $perfStart)); App = $app; Dwm = $dw; Shows = $shows })
            Copy-Item -LiteralPath $backup -Destination $settingsPath -Force   # restore between runs too
        }
    }
}
finally {
    Copy-Item -LiteralPath $backup -Destination $settingsPath -Force
}

# ---- Report ----
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("Motion blur perf A/B  $(Get-Date -Format s)  exe=$Exe  repeat=$Repeat  extra=$($Extra -join ' ')")
foreach ($mode in $Modes) {
    $all = $runs[$mode]
    $lines.Add(("[{0}] GPU 3D app {1} | dwm {2} | blur layers shown: {3}" -f $mode,
        (Stats ($all | ForEach-Object { $_.App } | ForEach-Object { $_ })),
        (Stats ($all | ForEach-Object { $_.Dwm } | ForEach-Object { $_ })),
        (($all | Measure-Object -Property Shows -Sum).Sum)))
}
$baseMode = $Modes[0]
$fail = $false
$lines.Add('')
$lines.Add(('{0,-44} {1}' -f 'Trace (median p95 ms / gaps >34 ms, all runs)', (($Modes | ForEach-Object { '{0,16}' -f $_ }) -join '')))
$names = $runs[$baseMode][0].Traces.Keys
foreach ($name in $names) {
    $row = '{0,-44}' -f ($name.Substring(0, [math]::Min(44, $name.Length)))
    $agg = @{}
    foreach ($mode in $Modes) {
        $ts = @($runs[$mode] | ForEach-Object { $_.Traces[$name] } | Where-Object { $_ })
        $agg[$mode] = [pscustomobject]@{ P95 = (Median ($ts | ForEach-Object { $_.P95 })); Over34 = (($ts | Measure-Object -Property Over34 -Sum).Sum) }
        $row += '{0,16}' -f ("{0:0.0} / {1}" -f $agg[$mode].P95, $agg[$mode].Over34)
    }
    foreach ($mode in $Modes | Select-Object -Skip 1) {
        if (($agg[$mode].P95 - $agg[$baseMode].P95) -gt 1.0 -or ($agg[$mode].Over34 - $agg[$baseMode].Over34) -gt 2 * $Repeat) { $row += "   <-- $mode worse"; $fail = $true }
    }
    $lines.Add($row)
}
if ($LowPower) {
    foreach ($mode in $Modes) {
        $n = ($runs[$mode] | Measure-Object -Property Shows -Sum).Sum
        if ($n -gt 0) { $lines.Add("FAIL: performance mode showed $n blur layers in [$mode]"); $fail = $true }
    }
}
$lines.Add('')
$lines.Add($(if ($fail) { 'RESULT: FAIL (see <-- rows)' } else { 'RESULT: PASS' }))
$lines | Set-Content -LiteralPath $Out -Encoding utf8
$lines | ForEach-Object { Write-Host $_ }
Write-Host "Report: $Out"
if ($fail) { exit 1 }
