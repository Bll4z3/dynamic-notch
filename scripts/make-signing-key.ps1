# Makes the Notch Link phone app's release signing key, once. Run it yourself: keytool asks you to choose a password
# (and asks for it again); nothing here stores it. Every APK you publish must be signed with this same key, or phones
# that already have the app can't update to it (only uninstall and reinstall), so back the .jks file up somewhere safe
# and remember the password.
#
#   .\scripts\make-signing-key.ps1                         key in %USERPROFILE%\.android\notch-link-release.jks
#   .\scripts\make-signing-key.ps1 -KeyStore D:\keys\notch-link.jks
#
# It also writes phone-app\keystore.properties (not in git), which tells the release build where the key is.
# Then build a signed APK with scripts\make-apk.ps1.
param(
    [string]$KeyStore = (Join-Path $env:USERPROFILE '.android\notch-link-release.jks'),
    [string]$Alias = 'notchlink'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$props = Join-Path $root 'phone-app\keystore.properties'

$keytool = Join-Path $env:ProgramFiles 'Android\Android Studio\jbr\bin\keytool.exe'
if (-not (Test-Path $keytool)) {
    $keytool = (Get-Command keytool.exe -ErrorAction SilentlyContinue).Source
    if (-not $keytool) { throw "keytool not found: install Android Studio (it ships a JDK with keytool)." }
}

if (Test-Path $KeyStore) {
    Write-Host "A key already exists at $KeyStore. It is never overwritten (replacing it would stop installed copies updating)." -ForegroundColor Yellow
} else {
    New-Item -ItemType Directory -Force (Split-Path -Parent $KeyStore) | Out-Null
    Write-Host "Making the release key. Choose a strong password and keep it: you'll need it for every release." -ForegroundColor Yellow
    # PKCS12: one password for the store and the key. RSA 4096, valid ~27 years.
    & $keytool -genkeypair -v -keystore $KeyStore -storetype PKCS12 -alias $Alias -keyalg RSA -keysize 4096 -validity 10000 `
        -dname 'CN=Notch Link, O=Dynamic Notch'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $KeyStore)) { throw "keytool didn't make the key." }
}

$storeFile = $KeyStore.Replace('\', '/')
@"
# Release signing for the Notch Link phone app (scripts/make-apk.ps1). Not in git. The password is never stored here:
# make-apk.ps1 asks for it (or reads NOTCHLINK_STORE_PASSWORD).
storeFile=$storeFile
keyAlias=$Alias
"@ | Set-Content -Path $props -Encoding ascii

Write-Host ""
Write-Host "Key: $KeyStore (alias $Alias)" -ForegroundColor Green
Write-Host "Wrote $props"
Write-Host "Back up the key file now (a USB stick or a password manager): losing it, or its password, means a new key and" -ForegroundColor Yellow
Write-Host "everyone reinstalling the app." -ForegroundColor Yellow
