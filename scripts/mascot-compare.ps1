# Pixel check for the Nib mascots: groups `DynamicNotch.exe --mascot-dump <folder>`'s mascot-hashes.txt the way
# scripts/mascot-spec-hashes.js groups the spec's frames (FNV-1a of each sprite group's 432 frame hashes), and compares
# them with that script's output saved to a file. Prints every group that differs; exit code 1 if any.
#   .\scripts\mascot-compare.ps1 -Dump <folder>\mascot-hashes.txt -Spec <spec-groups.txt>
param([Parameter(Mandatory)][string]$Dump, [Parameter(Mandatory)][string]$Spec)
$ErrorActionPreference = 'Stop'

function Get-Fnv([byte[]]$bytes) {
    [uint64]$h = 2166136261
    foreach ($b in $bytes) { $h = $h -bxor $b; $h = ($h * 16777619) % 4294967296 }
    return '{0:x8}' -f $h
}

$groups = [ordered]@{}
foreach ($line in Get-Content $Dump) {
    if (-not $line) { continue }
    $p = $line.Split(' ')
    $k = "$($p[0]) $($p[1])"
    if (-not $groups.Contains($k)) { $groups[$k] = [System.Collections.Generic.List[string]]::new() }
    $groups[$k].Add($p[3])
}
$ours = @{}
foreach ($k in $groups.Keys) { $ours[$k] = Get-Fnv ([System.Text.Encoding]::UTF8.GetBytes(($groups[$k] -join "`n"))) }

$bad = 0
foreach ($line in Get-Content $Spec) {
    if (-not $line) { continue }
    $p = $line.Split(' ')
    $k = "$($p[0]) $($p[1])"
    if ($ours[$k] -ne $p[2]) { Write-Host "DIFF $k  spec $($p[2])  port $($ours[$k])"; $bad++ }
}
if ($bad -eq 0) { Write-Host "All $($ours.Count) sprite groups match the spec pixel for pixel." } else { Write-Host "$bad group(s) differ."; exit 1 }
