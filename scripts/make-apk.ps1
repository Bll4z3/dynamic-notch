# Builds the signed Notch Link phone app for a release: NotchLink-vX.Y.Z.apk, next to the Windows zips and setup.
#
#   .\scripts\make-apk.ps1 -Version 2.12.0              build it into artifacts\release-2.12.0
#   .\scripts\make-apk.ps1 -Version 2.12.0 -Upload      ...and attach it to the GitHub release v2.12.0 (made first)
#
# Needs the release key (scripts\make-signing-key.ps1, once) and asks for its password, which only goes to this one
# Gradle run (set NOTCHLINK_STORE_PASSWORD to skip the question). The app's versionName becomes X.Y.Z and its
# versionCode X*10000 + Y*100 + Z, so each release installs over the last. The APK is checked before it's copied:
# it must be signed, with the release key (not the debug one).
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d{1,2}\.\d{1,2}$')][string]$Version,
    [switch]$Upload,
    [string]$OutDir
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$phone = Join-Path $root 'phone-app'
if (-not $OutDir) { $OutDir = Join-Path $root "artifacts\release-$Version" }

# ---- The key --------------------------------------------------------------------------------------------------------
$propsFile = Join-Path $phone 'keystore.properties'
if (-not (Test-Path $propsFile)) { throw "No release key set up: run .\scripts\make-signing-key.ps1 first." }
$props = @{}
foreach ($line in Get-Content $propsFile) { if ($line -match '^\s*([^#=]+?)\s*=\s*(.*)$') { $props[$Matches[1]] = $Matches[2] } }
if (-not $props.storeFile -or -not (Test-Path $props.storeFile)) { throw "The key in keystore.properties isn't there: $($props.storeFile)" }

$hadPassword = [bool]$env:NOTCHLINK_STORE_PASSWORD
if (-not $hadPassword) {
    $secure = Read-Host "Password for $($props.storeFile)" -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { $env:NOTCHLINK_STORE_PASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
}

# ---- Build ----------------------------------------------------------------------------------------------------------
$env:JAVA_HOME = Join-Path $env:ProgramFiles 'Android\Android Studio\jbr'
if (-not (Test-Path $env:JAVA_HOME)) { throw "Android Studio's JDK not found at $env:JAVA_HOME" }
Push-Location $phone
try {
    Write-Host "Building Notch Link $Version (release, signed)..." -ForegroundColor Yellow
    & .\gradlew.bat ':app:assembleRelease' "-PappVersion=$Version" --console=plain -q
    if ($LASTEXITCODE -ne 0) { throw "The release build failed (a wrong key password fails here too)." }
} finally {
    Pop-Location
    if (-not $hadPassword) { Remove-Item Env:NOTCHLINK_STORE_PASSWORD -ErrorAction SilentlyContinue }
}

# The build folder may be outside the repo (buildRoot in local.properties, see phone-app\build.gradle.kts).
$buildRoot = $null
$local = Join-Path $phone 'local.properties'
if (Test-Path $local) {
    $m = Select-String -Path $local -Pattern '^buildRoot=(.*)$' | Select-Object -First 1
    if ($m) { $buildRoot = $m.Matches[0].Groups[1].Value.Replace('\:', ':').Replace('\\', '\').Trim() }
}
$appBuild = if ($buildRoot) { Join-Path $buildRoot 'app' } else { Join-Path $phone 'app\build' }
$apk = Join-Path $appBuild 'outputs\apk\release\app-release.apk'
if (-not (Test-Path $apk)) { throw "No signed APK at $apk (is keystore.properties right?)" }

# ---- Check the signature --------------------------------------------------------------------------------------------
$sdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$apksigner = Get-ChildItem (Join-Path $sdk 'build-tools') -Directory | Sort-Object { [version]($_.Name -replace '[^\d.].*$', '') } -Descending |
    ForEach-Object { Join-Path $_.FullName 'apksigner.bat' } | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($apksigner) {
    # apksigner's Java prints warnings on stderr (e.g. "A restricted method in java.lang.System has been called"). With
    # 'Stop', Windows PowerShell 5.1 turns any stderr line from a native command into a terminating error, so run it with
    # 'Continue' and judge it by its exit code alone; warning lines are dropped from what's checked.
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $certs = & $apksigner verify --print-certs $apk 2>&1 | ForEach-Object { "$_" } | Where-Object { $_ -notmatch '^\s*WARNING' } }
    finally { $ErrorActionPreference = $prev }
    if ($LASTEXITCODE -ne 0) { throw "The APK isn't signed properly:`n$($certs -join "`n")" }
    if ($certs -match 'CN=Android Debug') { throw "The APK is signed with the debug key, not the release key." }
    $subject = ($certs | Select-String 'certificate DN' | Select-Object -First 1).Line
    Write-Host "Signed: $subject" -ForegroundColor Green
} else {
    Write-Host "apksigner not found (Android SDK build-tools): skipping the signature check." -ForegroundColor Yellow
}

# ---- Copy (and upload) ----------------------------------------------------------------------------------------------
New-Item -ItemType Directory -Force $OutDir | Out-Null
$out = Join-Path $OutDir "NotchLink-v$Version.apk"
Copy-Item $apk $out -Force
$hash = (Get-FileHash $out -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host ("{0} ({1:N1} MB)" -f $out, ((Get-Item $out).Length / 1MB)) -ForegroundColor Green
Write-Host "SHA-256 $hash"

if ($Upload) {
    $gh = Join-Path $env:ProgramFiles 'GitHub CLI\gh.exe'
    if (-not (Test-Path $gh)) { $gh = 'gh' }
    & $gh release upload "v$Version" $out --clobber
    if ($LASTEXITCODE -ne 0) { throw "Couldn't attach it to release v$Version (make the release first)." }
    Write-Host "Attached to release v$Version." -ForegroundColor Green
}
