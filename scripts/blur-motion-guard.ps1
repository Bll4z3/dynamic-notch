# Motion-blur guard (docs/BLUR-PLAN.md): proves the blur work never changed an animation.
#   .\scripts\blur-motion-guard.ps1            check (exit 1 on any problem)
#   .\scripts\blur-motion-guard.ps1 -Record    record the baseline (once, before any blur work: Phase 0)
#
# 1. The protected motion files must be byte-for-byte the baseline (SHA-256).
# 2. Every other C# change since the baseline commit is scanned: an added or removed line that starts, retargets,
#    snaps or re-times an animation fails, unless it is tagged `// blur` (a blur sprite / brush, or a read-only use).
#    New blur-only files are skipped whole.
param([switch]$Record)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$baselinePath = Join-Path $PSScriptRoot 'blur-motion-baseline.json'
$protected = @(
    'src/DynamicNotch.WinUI/Theme/Motion.cs',
    'src/DynamicNotch.WinUI/Views/ClaudeMotion.cs',
    'src/DynamicNotch.WinUI/Views/PhoneMotion.cs',
    'src/DynamicNotch.WinUI/Views/Mascot/MascotMotion.cs',
    'src/DynamicNotch.WinUI/Animation/CompSpring.cs',
    'src/DynamicNotch.WinUI/Animation/SpringModel.cs',
    'src/DynamicNotch.WinUI/Animation/Motions.cs',
    'src/DynamicNotch.WinUI/Animation/Anim.cs'
)
# Files that only exist for the blur (they can't change an animation).
$blurOnly = @(
    'src/DynamicNotch.WinUI/Animation/MotionBlur.cs',
    'src/DynamicNotch.WinUI/Animation/MotionBlurSelfTest.cs',
    'src/DynamicNotch.WinUI/Views/BlurTuning.cs',
    'src/DynamicNotch.WinUI/Views/TrackSoftCopy.cs'
)
# Lines that touch animation behaviour.
$risky = 'SetTarget\(|\.Snap\(|\.Impulse\(|StartAnimation\(|StopAnimation\(|InsertKeyFrame|InsertExpressionKeyFrame|DelayTime|\.Duration\s*=|SpringPreset|FromResponse\(|ImplicitAnimations|CreateScopedBatch'

function Get-Hash($rel) { (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $root $rel)).Hash }

if ($Record) {
    $commit = (git -C $root rev-parse HEAD).Trim()
    $dirty = git -C $root status --porcelain -- $protected
    if ($dirty) { throw "Protected files have uncommitted changes; record the baseline from a clean tree." }
    $data = [ordered]@{ commit = $commit; recorded = (Get-Date).ToString('s'); files = [ordered]@{} }
    foreach ($f in $protected) { $data.files[$f] = Get-Hash $f }
    $data | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $baselinePath -Encoding utf8
    Write-Host "Baseline recorded at $commit for $($protected.Count) files."
    exit 0
}

if (-not (Test-Path $baselinePath)) { throw "No baseline: run with -Record first." }
$base = Get-Content -LiteralPath $baselinePath -Raw | ConvertFrom-Json
$problems = New-Object System.Collections.Generic.List[string]

# 1. Protected files unchanged.
foreach ($f in $protected) {
    $want = $base.files.$f
    if (-not $want) { $problems.Add("baseline has no hash for $f"); continue }
    if ((Get-Hash $f) -ne $want) { $problems.Add("CHANGED protected motion file: $f") }
}

# 2. Scan every other C# change since the baseline commit (committed and uncommitted).
$ErrorActionPreference = 'Continue'   # git writes line-ending notices to stderr
$diff = git -C $root -c core.safecrlf=false diff --unified=0 $base.commit -- 'src/*.cs' 2>$null
$file = ''
foreach ($line in $diff) {
    if ($line -match '^\+\+\+ b/(.+)$') { $file = $Matches[1]; continue }
    if ($line -match '^(\+\+\+|---) ') { continue }
    if ($blurOnly -contains $file) { continue }
    if ($line -notmatch '^[+-]') { continue }
    $text = $line.Substring(1)
    if ($text -match '//\s*blur\b') { continue }
    if ($text -match $risky) { $problems.Add("$file : $($line.Trim())") }
}

# New untracked .cs files outside the blur-only list are scanned too.
$untracked = git -C $root ls-files --others --exclude-standard -- 'src/*.cs'
foreach ($u in $untracked) {
    if ($blurOnly -contains $u) { continue }
    $n = 0
    foreach ($text in Get-Content -LiteralPath (Join-Path $root $u)) {
        $n++
        if ($text -match '//\s*blur\b') { continue }
        if ($text -match $risky) { $problems.Add("$u ($n, new file) : $($text.Trim())") }
    }
}

if ($problems.Count -gt 0) {
    Write-Host "Motion guard FAILED ($($problems.Count)):" -ForegroundColor Red
    $problems | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host "Motion guard passed: $($protected.Count) motion files unchanged since $($base.commit.Substring(0,7)); no animation line changed elsewhere." -ForegroundColor Green
exit 0
