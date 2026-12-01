# Builds the signed identity package the setup registers so installed copies get package identity (app notifications):
#     artifacts\identity\DynamicNotch-Identity.msix   (Package\Identity\AppxManifest.xml + Package\Assets, no app files)
#     artifacts\identity\DynamicNotch-Identity.cer    (the public half of the signing certificate; the setup trusts it
#                                                      for the current user, in Cert:\CurrentUser\TrustedPeople)
#
#   .\scripts\make-identity-package.ps1                 version from the csproj
#   .\scripts\make-identity-package.ps1 -Version 2.12.0
#
# Signing: a self-signed "CN=Dynamic Notch" code-signing certificate kept in this PC's Cert:\CurrentUser\My (created on
# the first run, valid 10 years). Keep using the same one: copies already installed trust only that certificate, and a
# new one just means the next setup trusts the new one too. Its private key never leaves the certificate store and must
# never be committed or uploaded. Back it up with: Export-PfxCertificate (see the end of this script's output).
#
# makeappx/signtool come from the Windows SDK, or from the Microsoft.Windows.SDK.BuildTools NuGet package that every
# restore of the app already downloads.
param([string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'artifacts\identity'
$layout = Join-Path $out 'layout'
$subject = 'CN=Dynamic Notch'
$friendly = 'Dynamic Notch identity package signing'

if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root 'src\DynamicNotch.WinUI\DynamicNotch.WinUI.csproj'))).Project.PropertyGroup.Version |
        Where-Object { $_ } | Select-Object -First 1
}
$v = [version]$Version
$packageVersion = '{0}.{1}.{2}.0' -f $v.Major, $v.Minor, [math]::Max($v.Build, 0)

function Find-SdkTool([string]$name) {
    $cmd = Get-Command "$name.exe" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $hostArch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
    $roots = @("${env:ProgramFiles(x86)}\Windows Kits\10\bin", "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools")
    $hit = foreach ($r in $roots) {
        if (Test-Path $r) {
            Get-ChildItem $r -Recurse -Filter "$name.exe" -ErrorAction SilentlyContinue |
                Where-Object { $_.Directory.Name -eq $hostArch } | Sort-Object FullName -Descending
        }
    }
    $hit = $hit | Select-Object -First 1
    if (-not $hit) { throw "$name.exe not found. Restore the app once (dotnet restore) or install the Windows SDK." }
    $hit.FullName
}

function Get-SigningCert {
    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $subject -and $_.FriendlyName -eq $friendly -and $_.HasPrivateKey } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if ($cert -and $cert.NotAfter -gt (Get-Date).AddDays(30)) { return $cert }
    Write-Host "Creating the signing certificate ($subject) in Cert:\CurrentUser\My"
    New-SelfSignedCertificate -Type Custom -Subject $subject -FriendlyName $friendly -KeyUsage DigitalSignature `
        -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -CertStoreLocation 'Cert:\CurrentUser\My' `
        -NotAfter (Get-Date).AddYears(10) -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
}

$makeappx = Find-SdkTool 'makeappx'
$signtool = Find-SdkTool 'signtool'
$cert = Get-SigningCert

if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $layout 'Assets') | Out-Null
Copy-Item (Join-Path $root 'Package\Assets\*') (Join-Path $layout 'Assets') -Recurse -Force
(Get-Content (Join-Path $root 'Package\Identity\AppxManifest.xml') -Raw).Replace('__VERSION__', $packageVersion) |
    Set-Content (Join-Path $layout 'AppxManifest.xml') -Encoding utf8

$msix = Join-Path $out 'DynamicNotch-Identity.msix'
$cer = Join-Path $out 'DynamicNotch-Identity.cer'
# /nv: the package has no app files of its own (they live in the external location), which makeappx would reject.
& $makeappx pack /o /nv /d $layout /p $msix | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'makeappx failed' }
& $signtool sign /q /fd SHA256 /s My /sha1 $cert.Thumbprint $msix
if ($LASTEXITCODE -ne 0) { throw 'signtool failed' }
Export-Certificate -Cert $cert -FilePath $cer | Out-Null

Write-Host "Built $msix ($packageVersion), signed with $($cert.Thumbprint)"
Write-Host "Certificate: $cer"
Write-Host "Back up the signing key (keep it private): Export-PfxCertificate -Cert Cert:\CurrentUser\My\$($cert.Thumbprint) -FilePath <file>.pfx -Password (Read-Host -AsSecureString)"
