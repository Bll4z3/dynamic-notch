# Notch Link test client: talks to the notch's Notch Link server like the phone app will (docs/protocol.md).
# Works in Windows PowerShell 5.1 and PowerShell 7. Nothing to install.
#
#   .\scripts\notchlink-test.ps1                          hello, one text message, a ping, then disconnect
#   .\scripts\notchlink-test.ps1 -Message "hi from PC"    send your own text
#   .\scripts\notchlink-test.ps1 -Interactive             type lines to send as text messages (empty line quits)
#   .\scripts\notchlink-test.ps1 -Check                   protocol checks (bad JSON, no hello, version mismatch...)
#   .\scripts\notchlink-test.ps1 -Server 192.168.1.20     another PC on your network
#
# Watch what the notch received in %LocalAppData%\DynamicNotch\logs\notch-link.log
# (Settings > Notch Link > Open log folder). Turn Notch Link on in Settings first, or run the headless dev server:
#   & "src\DynamicNotch.WinUI\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\DynamicNotch.exe" --notchlink-server
param(
    [string]$Server = '127.0.0.1',
    [int]$Port = 52525,
    [string]$Message = 'hello from the test script',
    [switch]$Interactive,
    [switch]$Check
)
$ErrorActionPreference = 'Stop'
$deviceId = '00000000-0000-4000-8000-000000000001'

function New-Envelope([string]$type, $payload, [int]$v = 1) {
    $ts = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    return (@{ v = $v; type = $type; id = [guid]::NewGuid().ToString(); ts = $ts; payload = $payload } | ConvertTo-Json -Compress -Depth 5)
}

function Connect-Link {
    $ws = New-Object System.Net.WebSockets.ClientWebSocket
    $ws.Options.KeepAliveInterval = [TimeSpan]::Zero
    $null = $ws.ConnectAsync([Uri]"ws://${Server}:$Port/ws", [Threading.CancellationToken]::None).GetAwaiter().GetResult()
    return $ws
}

function Send-Text($ws, [string]$text) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($text)
    $seg = New-Object 'ArraySegment[byte]' (, $bytes)
    $null = $ws.SendAsync($seg, [System.Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
    Write-Host "-> $text" -ForegroundColor DarkCyan
}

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
        Write-Host "<- $f" -ForegroundColor Green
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

$hello = @{ minV = 1; deviceId = $deviceId; deviceName = 'Test script'; model = 'PowerShell'; platform = 'test'; app = '0.0.0' }

if ($Check) {
    $results = @()
    function Test-Case([string]$name, [scriptblock]$body) {
        Write-Host "`n== $name" -ForegroundColor Yellow
        $ok = $false
        try { $ok = & $body } catch { Write-Host "   $($_.Exception.Message)" -ForegroundColor Red }
        $script:results += [pscustomobject]@{ Check = $name; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }) }
    }

    Test-Case 'hello -> hello_ok' {
        $ws = Connect-Link; Send-Text $ws (New-Envelope 'hello' $hello)
        $f = Show-Frames $ws 1; Close-Link $ws
        $f.Count -eq 1 -and $f[0] -match '"type":"hello_ok"' -and $f[0] -match '"heartbeatSec":25'
    }
    Test-Case 'ping -> pong (same id in re)' {
        $ws = Connect-Link; Send-Text $ws (New-Envelope 'hello' $hello); $null = Show-Frames $ws 1
        $ping = New-Envelope 'ping' @{}; $id = ($ping | ConvertFrom-Json).id
        Send-Text $ws $ping; $f = Show-Frames $ws 1; Close-Link $ws
        $f[0] -match '"type":"pong"' -and $f[0] -match [regex]::Escape($id)
    }
    Test-Case 'text message -> delivered ack' {
        $ws = Connect-Link; Send-Text $ws (New-Envelope 'hello' $hello); $null = Show-Frames $ws 1
        $m = New-Envelope 'message' @{ kind = 'text'; text = 'check message' }; $id = ($m | ConvertFrom-Json).id
        Send-Text $ws $m; $f = Show-Frames $ws 1
        Send-Text $ws $m; $g = Show-Frames $ws 1; Close-Link $ws   # the duplicate is acked again, not shown twice
        $f[0] -match '"state":"delivered"' -and $f[0] -match [regex]::Escape($id) -and $g[0] -match '"state":"delivered"'
    }
    Test-Case 'unknown type -> non-fatal unknown_type' {
        $ws = Connect-Link; Send-Text $ws (New-Envelope 'hello' $hello); $null = Show-Frames $ws 1
        Send-Text $ws (New-Envelope 'teleport' @{}); $f = Show-Frames $ws 1
        $open = $ws.State -eq 'Open'; Close-Link $ws
        $f[0] -match '"code":"unknown_type"' -and $open
    }
    Test-Case 'message before hello -> unauthorized, close 4003' {
        $ws = Connect-Link; Send-Text $ws (New-Envelope 'message' @{ kind = 'text'; text = 'sneaky' })
        $f = Show-Frames $ws 2; Close-Link $ws
        $f[0] -match '"code":"unauthorized"' -and $f[-1] -match '<closed 4003'
    }
    Test-Case 'bad JSON -> bad_request, close 4002' {
        $ws = Connect-Link; Send-Text $ws '{ this is not json'
        $f = Show-Frames $ws 2; Close-Link $ws
        $f[0] -match '"code":"bad_request"' -and $f[-1] -match '<closed 4002'
    }
    Test-Case 'version 2-3 only -> unsupported_version, close 4001' {
        $ws = Connect-Link
        $h = $hello.Clone(); $h.minV = 2
        Send-Text $ws (New-Envelope 'hello' $h 3)
        $f = Show-Frames $ws 2; Close-Link $ws
        $f[0] -match '"code":"unsupported_version"' -and $f[0] -match '"max":1' -and $f[-1] -match '<closed 4001'
    }
    Test-Case 'newer phone (v1-3) -> hello_ok with v 1' {
        $ws = Connect-Link; Send-Text $ws (New-Envelope 'hello' $hello 3)
        $f = Show-Frames $ws 1; Close-Link $ws
        $f[0] -match '"type":"hello_ok"' -and $f[0] -match '"v":1,"pcId"'
    }
    Test-Case 'second connection from the same phone -> old one closed 4009' {
        $a = Connect-Link; Send-Text $a (New-Envelope 'hello' $hello); $null = Show-Frames $a 1
        $b = Connect-Link; Send-Text $b (New-Envelope 'hello' $hello); $null = Show-Frames $b 1
        $f = Show-Frames $a 1; Close-Link $a; Close-Link $b
        $f[-1] -match '<closed 4009'
    }
    Test-Case 'no hello for 10 s -> handshake_timeout, close 4008' {
        $ws = Connect-Link
        $f = Show-Frames $ws 2 13000; Close-Link $ws
        $f[0] -match '"code":"handshake_timeout"' -and $f[-1] -match '<closed 4008'
    }

    Write-Host ''
    $results | Format-Table -AutoSize | Out-Host
    if ($results.Result -contains 'FAIL') { exit 1 } else { exit 0 }
}

$ws = Connect-Link
Write-Host "Connected to ws://${Server}:$Port/ws" -ForegroundColor Yellow
Send-Text $ws (New-Envelope 'hello' $hello)
$null = Show-Frames $ws 1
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
