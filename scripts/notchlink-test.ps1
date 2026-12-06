# Notch Link test client: talks to the notch's Notch Link server like the phone app does (docs/protocol.md), over
# wss:// with the PC's certificate pinned. Works in Windows PowerShell 5.1 and PowerShell 7. Nothing to install.
#
# Pair first (once), then the other modes reuse the saved token:
#   .\scripts\notchlink-test.ps1 -Pair                        pair using the dev server's pairing link (see below)
#   .\scripts\notchlink-test.ps1 -Pair -PairLink "notchlink://pair?..."   pair with a link copied from Settings
#   .\scripts\notchlink-test.ps1                              hello, one text message, a ping, then disconnect
#   .\scripts\notchlink-test.ps1 -Message "hi from PC"        send your own text
#   .\scripts\notchlink-test.ps1 -Interactive                 type lines to send as text messages (empty line quits)
#   .\scripts\notchlink-test.ps1 -Check                       protocol and security checks (needs the dev server below)
#   .\scripts\notchlink-test.ps1 -Unpair                      unpair this test client
#   .\scripts\notchlink-test.ps1 -Server 192.168.1.20         another PC on your network
#
# The dev server makes a fresh pairing code whenever the last one is used and allows pairing without asking:
#   & "src\DynamicNotch.WinUI\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\DynamicNotch.exe" --notchlink-server --loopback --pair --auto-allow
# It writes the link to %LocalAppData%\DynamicNotch\logs\notch-link-pair.txt. Pairing against the real notch instead
# (Settings > Notch Link > Pair a phone > Copy pairing link, then -Pair -PairLink "...") shows the Allow prompt.
# The token and pinned fingerprint are saved in %TEMP%\notchlink-test.json.
# Watch what the notch received in %LocalAppData%\DynamicNotch\logs\notch-link.log.
param(
    [string]$Server = '127.0.0.1',
    [int]$Port = 52525,
    [string]$Message = 'hello from the test script',
    [switch]$Pair,
    [string]$PairLink,
    [switch]$Interactive,
    [switch]$Check,
    [switch]$Unpair
)
$ErrorActionPreference = 'Stop'
$deviceId = '00000000-0000-4000-8000-000000000001'
$stateFile = Join-Path $env:TEMP 'notchlink-test.json'
$pairFile = Join-Path $env:LOCALAPPDATA 'DynamicNotch\logs\notch-link-pair.txt'

# Certificate pinning: accept the server only if SHA-256(cert DER) equals the pinned fingerprint (protocol.md §12).
# Compiled C#, because a PowerShell script block can't run on the TLS callback's thread.
if (-not ('NotchLinkPin' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
public static class NotchLinkPin {
    public static string Pinned;   // 64 hex chars, or null = accept any (first contact while pairing: the link has the pin)
    public static string LastSeen;
    public static bool Check(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errors) {
        if (cert == null) return false;
        using (var sha = SHA256.Create()) {
            var hex = BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-", "").ToLowerInvariant();
            LastSeen = hex;
            return Pinned == null || string.Equals(hex, Pinned, StringComparison.Ordinal);
        }
    }
    public static RemoteCertificateValidationCallback Callback() { return Check; }
}
'@
}

function Get-State { if (Test-Path $stateFile) { Get-Content $stateFile -Raw | ConvertFrom-Json } else { $null } }

function New-Envelope([string]$type, $payload, [int]$v = 1) {
    $ts = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    return (@{ v = $v; type = $type; id = [guid]::NewGuid().ToString(); ts = $ts; payload = $payload } | ConvertTo-Json -Compress -Depth 5)
}

function Connect-Link([string]$fingerprint) {
    [NotchLinkPin]::Pinned = $fingerprint
    $ws = New-Object System.Net.WebSockets.ClientWebSocket
    $ws.Options.KeepAliveInterval = [TimeSpan]::Zero
    if ($PSVersionTable.PSVersion.Major -ge 7) { $ws.Options.RemoteCertificateValidationCallback = [NotchLinkPin]::Callback() }
    else { [System.Net.ServicePointManager]::ServerCertificateValidationCallback = [NotchLinkPin]::Callback() }
    $null = $ws.ConnectAsync([Uri]"wss://${Server}:$Port/ws", [Threading.CancellationToken]::None).GetAwaiter().GetResult()
    return $ws
}

function Send-Text($ws, [string]$text) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($text)
    $seg = New-Object 'ArraySegment[byte]' (, $bytes)
    $null = $ws.SendAsync($seg, [System.Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
    Write-Host "-> $(Hide-Secrets $text)" -ForegroundColor DarkCyan
}

function Hide-Secrets([string]$s) { $s -replace '"(token|code)":"[^"]*"', '"$1":"***"' }

# Next frame as a string, '<closed CODE reason>' when the server closes, or $null after $timeoutMs.
function Receive-Frame($ws, [int]$timeoutMs = 3000) {
    $buffer = New-Object byte[] 65536
    $ms = New-Object IO.MemoryStream
    $cts = New-Object Threading.CancellationTokenSource $timeoutMs
    try {
        do {
            $seg = New-Object 'ArraySegment[byte]' (, $buffer)
            $r = $ws.ReceiveAsync($seg, $cts.Token).GetAwaiter().GetResult()
            if ($r.MessageType -eq [System.Net.WebSockets.WebSocketMessageType]::Close) {
                return "<closed $([int]$ws.CloseStatus) $($ws.CloseStatusDescription)>"
            }
            $ms.Write($buffer, 0, $r.Count)
        } while (-not $r.EndOfMessage)
        return [Text.Encoding]::UTF8.GetString($ms.ToArray())
    } catch [OperationCanceledException] { return $null }
    catch { if ($ws.State -ne 'Open') { return "<closed $([int]$ws.CloseStatus) $($ws.CloseStatusDescription)>" }; throw }
}

function Show-Frames($ws, [int]$count, [int]$timeoutMs = 3000) {
    $got = @()
    for ($i = 0; $i -lt $count; $i++) {
        $f = Receive-Frame $ws $timeoutMs
        if ($null -eq $f) { break }
        Write-Host "<- $(Hide-Secrets $f)" -ForegroundColor Green
        $got += $f
        if ($f.StartsWith('<closed')) { break }
    }
    return , $got
}

function Close-Link($ws) {
    if ($ws.State -eq 'Open') {
        try { $null = $ws.CloseAsync([System.Net.WebSockets.WebSocketCloseStatus]::NormalClosure, 'bye', [Threading.CancellationToken]::None).GetAwaiter().GetResult() } catch { }
    }
    $ws.Dispose()
}

# notchlink://pair?... -> hashtable of its query values.
function Read-PairLink([string]$link) {
    if (-not $link) {
        if (-not (Test-Path $pairFile)) { throw "No pairing link: pass -PairLink, or run the dev server with --pair ($pairFile)" }
        $link = (Get-Content $pairFile -Raw).Trim()
    }
    if ($link -notmatch '^notchlink://pair\?(.+)$') { throw 'Not a notchlink://pair link' }
    $q = @{}
    foreach ($kv in $Matches[1] -split '&') { $k, $v = $kv -split '=', 2; $q[$k] = [Uri]::UnescapeDataString($v) }
    return $q
}

$hello = @{ minV = 1; deviceId = $deviceId; deviceName = 'Test script'; model = 'PowerShell'; platform = 'test'; app = '0.0.0' }
function Hello-With([string]$token) { $h = $hello.Clone(); if ($token) { $h.token = $token }; return $h }

# Pairs with a link (or the dev server's current one): pair_request, pair_result, then hello on the same connection.
# Returns the frames; saves the token and fingerprint on success.
function Invoke-Pair([string]$link) {
    $q = Read-PairLink $link
    $ws = Connect-Link $q.fp
    $req = @{ code = $q.code; deviceId = $deviceId; deviceName = 'Test script'; model = 'PowerShell'; platform = 'test'; app = '0.0.0' }
    Send-Text $ws (New-Envelope 'pair_request' $req)
    $f = Show-Frames $ws 1 70000   # pair_result (the notch waits up to 60 s for Allow)
    if ($f.Count -eq 1 -and $f[0] -match '"ok":false') { $f += Show-Frames $ws 1 }   # then the 4003 close
    $result = $f | Where-Object { $_ -match '"type":"pair_result"' } | Select-Object -First 1
    if ($result -and ($result | ConvertFrom-Json).payload.ok) {
        $p = ($result | ConvertFrom-Json).payload
        @{ token = $p.token; fp = $q.fp; pcId = $p.pcId } | ConvertTo-Json | Set-Content $stateFile
        Send-Text $ws (New-Envelope 'hello' (Hello-With $p.token))
        $f += Show-Frames $ws 1
    }
    Close-Link $ws
    return , $f
}

function Connect-Paired {
    $s = Get-State
    if (-not $s) { throw 'Not paired yet: run with -Pair first.' }
    $ws = Connect-Link $s.fp
    Send-Text $ws (New-Envelope 'hello' (Hello-With $s.token))
    $f = Show-Frames $ws 1
    if (-not ($f.Count -eq 1 -and $f[0] -match '"type":"hello_ok"')) { Close-Link $ws; throw "Not accepted: $($f -join ' ')" }
    return $ws
}

if ($Pair) {
    $f = Invoke-Pair $PairLink
    if ($f -match '"type":"hello_ok"') { Write-Host "Paired. Token saved in $stateFile" -ForegroundColor Yellow; exit 0 }
    Write-Host 'Pairing failed.' -ForegroundColor Red; exit 1
}

if ($Unpair) {
    $ws = Connect-Paired
    Send-Text $ws (New-Envelope 'unpair' @{ deviceId = $deviceId; reason = 'user' })
    $null = Show-Frames $ws 1; Close-Link $ws
    Remove-Item $stateFile -ErrorAction SilentlyContinue
    Write-Host 'Unpaired.' -ForegroundColor Yellow
    exit 0
}

if ($Check) {
    $results = @()
    function Test-Case([string]$name, [scriptblock]$body) {
        Write-Host "`n== $name" -ForegroundColor Yellow
        $ok = $false
        try { $ok = & $body } catch { Write-Host "   $($_.Exception.Message)" -ForegroundColor Red }
        $script:results += [pscustomobject]@{ Check = $name; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }) }
    }
    function Wait-NewCode([string]$old) {
        for ($i = 0; $i -lt 20; $i++) { $q = Read-PairLink $null; if ($q.code -ne $old) { return }; Start-Sleep -Milliseconds 300 }
    }

    $used = $null
    Test-Case 'pair_request -> pair_result ok, then hello -> hello_ok (same connection)' {
        $script:used = (Read-PairLink $null)
        $f = Invoke-Pair $null
        ($f -match '"type":"pair_result"' -and $f -match '"ok":true') -and ($f -match '"type":"hello_ok"')
    }
    Test-Case 'reused pairing code -> pair_code_invalid, close 4003' {
        Wait-NewCode $script:used.code
        $ws = Connect-Link $script:used.fp
        Send-Text $ws (New-Envelope 'pair_request' @{ code = $script:used.code; deviceId = $deviceId; deviceName = 'Test script' })
        $f = Show-Frames $ws 2; Close-Link $ws
        $f[0] -match '"reason":"pair_code_invalid"' -and $f[-1] -match '<closed 4003'
    }
    Test-Case 'wrong certificate pinned -> TLS refused' {
        try { $ws = Connect-Link ('0' * 64); Close-Link $ws; $false } catch { Write-Host "   refused: $($_.Exception.InnerException.Message)"; $true }
    }
    Test-Case 'hello without a token -> unauthorized, close 4003' {
        $ws = Connect-Link (Get-State).fp; Send-Text $ws (New-Envelope 'hello' (Hello-With $null))
        $f = Show-Frames $ws 2; Close-Link $ws
        $f[0] -match '"code":"unauthorized"' -and $f[-1] -match '<closed 4003'
    }
    Test-Case 'hello with a wrong token -> unauthorized, close 4003' {
        $ws = Connect-Link (Get-State).fp; Send-Text $ws (New-Envelope 'hello' (Hello-With 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA'))
        $f = Show-Frames $ws 2; Close-Link $ws
        $f[0] -match '"code":"unauthorized"' -and $f[-1] -match '<closed 4003'
    }
    Test-Case 'paired hello -> hello_ok' {
        $ws = Connect-Paired; Close-Link $ws; $true
    }
    Test-Case 'ping -> pong (same id in re)' {
        $ws = Connect-Paired
        $ping = New-Envelope 'ping' @{}; $id = ($ping | ConvertFrom-Json).id
        Send-Text $ws $ping; $f = Show-Frames $ws 1; Close-Link $ws
        $f[0] -match '"type":"pong"' -and $f[0] -match [regex]::Escape($id)
    }
    Test-Case 'text message -> delivered ack' {
        $ws = Connect-Paired
        $m = New-Envelope 'message' @{ kind = 'text'; text = 'check message' }; $id = ($m | ConvertFrom-Json).id
        Send-Text $ws $m; $f = Show-Frames $ws 1
        Send-Text $ws $m; $g = Show-Frames $ws 1; Close-Link $ws   # the duplicate is acked again, not shown twice
        $f[0] -match '"state":"delivered"' -and $f[0] -match [regex]::Escape($id) -and $g[0] -match '"state":"delivered"'
    }
    Test-Case 'unknown type -> non-fatal unknown_type' {
        $ws = Connect-Paired
        Send-Text $ws (New-Envelope 'teleport' @{}); $f = Show-Frames $ws 1
        $open = $ws.State -eq 'Open'; Close-Link $ws
        $f[0] -match '"code":"unknown_type"' -and $open
    }
    Test-Case 'message before hello -> unauthorized, close 4003' {
        $ws = Connect-Link (Get-State).fp; Send-Text $ws (New-Envelope 'message' @{ kind = 'text'; text = 'sneaky' })
        $f = Show-Frames $ws 2; Close-Link $ws
        $f[0] -match '"code":"unauthorized"' -and $f[-1] -match '<closed 4003'
    }
    Test-Case 'bad JSON -> bad_request, close 4002' {
        $ws = Connect-Link (Get-State).fp; Send-Text $ws '{ this is not json'
        $f = Show-Frames $ws 2; Close-Link $ws
        $f[0] -match '"code":"bad_request"' -and $f[-1] -match '<closed 4002'
    }
    Test-Case 'version 2-3 only -> unsupported_version, close 4001' {
        $ws = Connect-Link (Get-State).fp
        $h = Hello-With (Get-State).token; $h.minV = 2
        Send-Text $ws (New-Envelope 'hello' $h 3)
        $f = Show-Frames $ws 2; Close-Link $ws
        $f[0] -match '"code":"unsupported_version"' -and $f[0] -match '"max":1' -and $f[-1] -match '<closed 4001'
    }
    Test-Case 'second connection from the same phone -> old one closed 4009' {
        $a = Connect-Paired; $b = Connect-Paired
        $f = Show-Frames $a 1; Close-Link $a; Close-Link $b
        $f[-1] -match '<closed 4009'
    }
    Test-Case 'no hello for 10 s -> handshake_timeout, close 4008' {
        $ws = Connect-Link (Get-State).fp
        $f = Show-Frames $ws 2 13000; Close-Link $ws
        $f[0] -match '"code":"handshake_timeout"' -and $f[-1] -match '<closed 4008'
    }
    Test-Case 'unpair -> close 4000, then the old token is refused (4003)' {
        $token = (Get-State).token
        $ws = Connect-Paired
        Send-Text $ws (New-Envelope 'unpair' @{ deviceId = $deviceId; reason = 'user' })
        $f = Show-Frames $ws 1; Close-Link $ws
        $ws = Connect-Link (Get-State).fp; Send-Text $ws (New-Envelope 'hello' (Hello-With $token))
        $g = Show-Frames $ws 2; Close-Link $ws
        Remove-Item $stateFile -ErrorAction SilentlyContinue
        $f[-1] -match '<closed 4000' -and $g[0] -match '"code":"unauthorized"' -and $g[-1] -match '<closed 4003'
    }
    Test-Case 'too many wrong codes -> rate_limited' {
        $q = Read-PairLink $null
        $last = $null
        for ($i = 0; $i -lt 6; $i++) {
            $ws = Connect-Link $q.fp
            Send-Text $ws (New-Envelope 'pair_request' @{ code = 'ZZZZ-ZZZZ'; deviceId = $deviceId; deviceName = 'Test script' })
            $last = Show-Frames $ws 2; Close-Link $ws
        }
        $last[0] -match '"reason":"rate_limited"'
    }

    Write-Host ''
    $results | Format-Table -AutoSize | Out-Host
    if ($results.Result -contains 'FAIL') { exit 1 } else { exit 0 }
}

$ws = Connect-Paired
Write-Host "Connected to wss://${Server}:$Port/ws" -ForegroundColor Yellow
if ($Interactive) {
    while ($true) {
        $line = Read-Host 'message'
        if ([string]::IsNullOrEmpty($line)) { break }
        Send-Text $ws (New-Envelope 'message' @{ kind = 'text'; text = $line })
        $null = Show-Frames $ws 5 800
    }
} else {
    Send-Text $ws (New-Envelope 'message' @{ kind = 'text'; text = $Message })
    Send-Text $ws (New-Envelope 'status' @{ battery = 82; charging = $true })
    Send-Text $ws (New-Envelope 'ping' @{})
    $null = Show-Frames $ws 5 1500
}
Close-Link $ws
Write-Host 'Disconnected.' -ForegroundColor Yellow
