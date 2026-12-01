# Run by the setup (installer\DynamicNotch.iss) as the signed-in user:
#   identity.ps1 -Register -AppDir <install folder> -Msix <DynamicNotch-Identity.msix> -Cer <DynamicNotch-Identity.cer>
#   identity.ps1 -Unregister
#
# Register makes DynamicNotch.exe in the install folder run with package identity, which is what Windows requires for
# reading app notifications:
#   1. Windows only installs packages whose signing certificate is trusted machine-wide (Cert:\LocalMachine\TrustedPeople;
#      the current user's store is ignored). If it isn't yet, this asks for administrator permission once (UAC) to add
#      the public certificate there. It only vouches for packages signed with the Dynamic Notch key.
#   2. Registers the identity package for this user against the install folder ("external location"). No admin rights.
# Windows 10 2004 (build 19041) or later; on older builds it does nothing.
#
# It never blocks the install: failures (including a declined UAC prompt) are written to %TEMP%\DynamicNotch-identity.log
# and the app still works, just without app notifications.
param([switch]$Register, [switch]$Unregister, [string]$AppDir, [string]$Msix, [string]$Cer)
$ErrorActionPreference = 'Stop'
$name = 'DynamicNotch.Desktop'
$log = Join-Path $env:TEMP 'DynamicNotch-identity.log'
function Log([string]$text) { Add-Content -Path $log -Value ('{0:u} {1}' -f (Get-Date), $text) -ErrorAction SilentlyContinue }

try {
    if ([Environment]::OSVersion.Version.Build -lt 19041) { Log 'Windows build older than 19041: skipped'; exit 0 }

    if ($Register) {
        $AppDir = $AppDir.TrimEnd('\')
        if (-not (Test-Path (Join-Path $AppDir 'DynamicNotch.exe'))) { throw "DynamicNotch.exe not found in $AppDir" }

        $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $Cer
        $trusted = "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)"
        if (-not (Test-Path $trusted)) {
            Log "Asking for administrator permission to trust certificate $($certificate.Thumbprint)"
            $quoted = $Cer.Replace("'", "''")
            $command = "Import-Certificate -FilePath '$quoted' -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null"
            # Throws when the user declines the prompt.
            Start-Process powershell.exe -Verb RunAs -Wait -WindowStyle Hidden `
                -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', $command
            if (-not (Test-Path $trusted)) { throw 'The certificate was not trusted (administrator permission declined?)' }
            Log "Trusted certificate $($certificate.Thumbprint)"
        }

        # A newer (or older) version updates the registration in place, which keeps the notification permission the
        # user already gave. Re-adding the same version is a no-op, unless it was registered against another folder:
        # Windows refuses that, so that registration is removed and added again.
        try {
            Add-AppxPackage -Path $Msix -ExternalLocation $AppDir -ForceUpdateFromAnyVersion
        }
        catch {
            $existing = Get-AppxPackage -Name $name
            if (-not $existing) { throw }
            Log "Add failed ($($_.Exception.Message.Trim())); re-registering $($existing.PackageFullName)"
            Remove-AppxPackage -Package $existing.PackageFullName
            Add-AppxPackage -Path $Msix -ExternalLocation $AppDir
        }
        Log "Registered $name for $AppDir"
    }
    elseif ($Unregister) {
        # The machine-wide certificate stays: removing it needs administrator permission again, and on its own it only
        # vouches for packages signed with the Dynamic Notch key.
        Get-AppxPackage -Name $name | ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName; Log "Removed $($_.PackageFullName)" }
    }
    exit 0
}
catch {
    Log "Failed: $($_.Exception.Message)"
    exit 1
}
