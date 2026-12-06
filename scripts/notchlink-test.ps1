# Notch Link test client: talks to the notch's Notch Link server like the phone app does (docs/protocol.md), over
# wss:// with the PC's certificate pinned. Works in Windows PowerShell 5.1 and PowerShell 7. Nothing to install.
#
# Pair first (once), then the other modes reuse the saved token:
#   .\scripts\notchlink-test.ps1 -Pair                        pair using the dev server's pairing link (see below)
#   .\scripts\notchlink-test.ps1 -Pair -PairLink "notchlink://pair?..."   pair with a link copied from Settings
#   .\scripts\notchlink-test.ps1                              hello, one text message, a ping, then disconnect
#   .\scripts\notchlink-test.ps1 -Message "hi from PC"        send your own text
#   .\scripts\notchlink-test.ps1 -Interactive                 type lines to send as text messages (empty line quits)
#   .\scripts\notchlink-test.ps1 -Burst 8                     8 messages back to back (like the phone's queue after a reconnect)
#   .\scripts\notchlink-test.ps1 -Typing                      "typing" for 2.5 s, then the message (the Phone page's typing bubble)
#   .\scripts\notchlink-test.ps1 -Listen [-Read] [-Seconds 120]   stay connected like a phone: show what the PC sends
#                                                             (the Phone page), ack it delivered (and read with -Read)
#   .\scripts\notchlink-test.ps1 -Check                       protocol and security checks (needs the dev server below)
#   .\scripts\notchlink-test.ps1 -CheckQueue                  the PC's offline queue: needs the dev server started with
#                                                             --greet "hi" (it sends a message after every hello)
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
    [switch]$Unpair,
    [switch]$CheckQueue,
    [int]$Burst = 0,
    [switch]$Typing,
    [switch]$Listen,
    [switch]$Read,
    [int]$Seconds = 120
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

# Acts like the phone on what the PC sent: a message gets a delivered ack (and read with -Read), a ping gets a pong.
function Answer-Frames($ws, $frames, [bool]$read) {
    foreach ($f in $frames) {
        if ($f.StartsWith('<closed')) { continue }
        $e = $f | ConvertFrom-Json
        if ($e.type -eq 'message') {
            Send-Text $ws (New-Envelope 'ack' @{ state = 'delivered'; ids = @($e.id) })
            if ($read) { Send-Text $ws (New-Envelope 'ack' @{ state = 'read'; ids = @($e.id) }) }
        }
        elseif ($e.type -eq 'ping') { Send-Text $ws (New-Envelope 'pong' @{ re = $e.id }) }
    }
}

# Frames until none comes for $quietMs, answering each at once with -answer (a timed-out receive aborts the socket, so
# nothing can be sent after the last one).
function Receive-Answering($ws, [int]$quietMs, [bool]$answer) {
    $got = @()
    while ($true) {
        $f = Receive-Frame $ws $quietMs
        if ($null -eq $f) { break }
        Write-Host "<- $(Hide-Secrets $f)" -ForegroundColor Green
        $got += $f
        if ($f.StartsWith('<closed')) { break }
        if ($answer) { Answer-Frames $ws @($f) $false }
    }
    return , $got
}

function Get-MessageIds($frames) {
    return , @($frames | Where-Object { $_ -match '"type":"message"' } | ForEach-Object { ($_ | ConvertFrom-Json).id })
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

if ($CheckQueue) {
    # The PC's offline queue (protocol.md §9), with the dev server's --greet sending a message after every hello:
    # messages not acked on one connection come back after the next hello with the same ids; acked ones never do.
    if (-not (Get-State)) { $null = Invoke-Pair $null }
    Write-Host "`n== 1: connect, receive the greeting, don't ack it" -ForegroundColor Yellow
    $ws = Connect-Paired; $a = Get-MessageIds (Receive-Answering $ws 3000 $false); Close-Link $ws
    if ($a.Count -eq 0) { Write-Host 'No message arrived: start the dev server with --greet "hi"' -ForegroundColor Red; exit 1 }
    Write-Host "`n== 2: reconnect: the same ids must be resent; ack everything" -ForegroundColor Yellow
    $ws = Connect-Paired; $b = Get-MessageIds (Receive-Answering $ws 3000 $true); Close-Link $ws
    $resent = @($a | Where-Object { $b -contains $_ }).Count -eq $a.Count
    Write-Host "`n== 3: reconnect: nothing acked may come back" -ForegroundColor Yellow
    $ws = Connect-Paired; $c = Get-MessageIds (Receive-Answering $ws 3000 $true); Close-Link $ws   # acked: nothing left queued
    $again = @($c | Where-Object { $b -contains $_ }).Count
    Write-Host ''
    Write-Host "Unacked messages resent with the same id: $(if ($resent) { 'PASS' } else { 'FAIL' })"
    Write-Host "Acked messages not resent:                $(if ($again -eq 0) { 'PASS' } else { 'FAIL' })"
    if ($resent -and $again -eq 0) { exit 0 } else { exit 1 }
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
        # Also empties the PC's offline queue for this test client (earlier -CheckQueue runs): acked as it arrives, so
        # the checks below see their own replies first.
        $ws = Connect-Paired; $null = Receive-Answering $ws 1500 $true; Close-Link $ws; $true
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
    Test-Case 'link message -> delivered ack' {
        $ws = Connect-Paired
        $m = New-Envelope 'message' @{ kind = 'link'; url = 'https://example.com/check'; title = 'Example' }; $id = ($m | ConvertFrom-Json).id
        Send-Text $ws $m; $f = Show-Frames $ws 1; Close-Link $ws
        $f[0] -match '"state":"delivered"' -and $f[0] -match [regex]::Escape($id)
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
if ($Burst -gt 0) {
    # All in one go, as fast as the socket takes them: the Phone page should stagger their entrances.
    for ($i = 1; $i -le $Burst; $i++) {
        Send-Text $ws (New-Envelope 'message' @{ kind = 'text'; text = "Burst message $i of $Burst" })
    }
    $null = Show-Frames $ws $Burst 2000
} elseif ($Typing) {
    Send-Text $ws (New-Envelope 'typing' @{ active = $true })
    Start-Sleep -Milliseconds 2500
    Send-Text $ws (New-Envelope 'message' @{ kind = 'text'; text = $Message })
    $null = Show-Frames $ws 1 2000
} elseif ($Listen) {
    # Like a phone with the chat open: everything the PC sends is shown and acked, until -Seconds run out.
    Write-Host "Listening for $Seconds s$(if ($Read) { ', acking read' })..." -ForegroundColor Yellow
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    while ([DateTime]::UtcNow -lt $until -and $ws.State -eq 'Open') {
        # One wait for the rest of the time: a receive that times out aborts the socket.
        $left = [int][Math]::Max(1, ($until - [DateTime]::UtcNow).TotalMilliseconds)
        $f = Show-Frames $ws 1 $left
        Answer-Frames $ws $f $Read.IsPresent
        if ($f.Count -gt 0 -and $f[0].StartsWith('<closed')) { break }
    }
} elseif ($Interactive) {
    while ($true) {
        $line = Read-Host 'message'
        if ([string]::IsNullOrEmpty($line)) { break }
        Send-Text $ws (New-Envelope 'message' @{ kind = 'text'; text = $line })
        $f = Show-Frames $ws 5 800
        Answer-Frames $ws $f $Read.IsPresent
    }
} else {
    Send-Text $ws (New-Envelope 'message' @{ kind = 'text'; text = $Message })
    Send-Text $ws (New-Envelope 'status' @{ battery = 82; charging = $true })
    Send-Text $ws (New-Envelope 'ping' @{})
    $null = Show-Frames $ws 5 1500
}
Close-Link $ws
Write-Host 'Disconnected.' -ForegroundColor Yellow
