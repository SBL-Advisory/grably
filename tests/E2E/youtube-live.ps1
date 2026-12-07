# Going live with a YouTube account end to end, against a fake Google on this PC (grably-dev fake-youtube) and a local
# RTMP server, never the real YouTube: the app is signed in (the sign-in written encrypted, as Grably keeps it), the Go
# live hotkey, a click on a screen, Enter in the pre-live bar with its title, the countdown and the live control bar.
# The log must say the broadcast is live only after the fake YouTube does; the Go live hotkey ends it. Then: the
# broadcast was created, bound and completed, the server received the stream, no recording was kept (as chosen), and
# no token or key is in settings.json or the log. Needs a Debug build (only Debug builds follow GRABLY_GOOGLE_ENDPOINTS).
param([switch]$Keep)
. "$PSScriptRoot\Common.ps1"
Add-Type -AssemblyName System.Security

function Get-FreePort {
    $socket = New-Object System.Net.Sockets.TcpListener ([System.Net.IPAddress]::Loopback), 0
    $socket.Start(); $port = $socket.LocalEndpoint.Port; $socket.Stop()
    return $port
}

$key = 'e2e-youtube-key-8a2f'
$refreshToken = 'fake-refresh-token-91c2d7' # FakeGoogle.RefreshToken
$rtmpPort = Get-FreePort
$googlePort = Get-FreePort

$runHome = New-GrablyHome 'youtube-live' @'
{ "hotkeys": {
    "captureRegion": "",
    "captureActiveWindow": "",
    "captureFullScreen": "",
    "toggleRecording": "Ctrl+Alt+Shift+F22",
    "pauseRecording": "Ctrl+Alt+Shift+F23",
    "goLive": "Ctrl+Alt+Shift+F21" },
  "recording": { "recordSystemAudio": true, "recordMicrophone": false, "showCountdown": true, "webcamEnabled": false },
  "streaming": { "method": "youTubeAccount", "lastTitle": "E2E broadcast", "privacy": "private", "quality": "Hd720", "keepLocalCopy": false } }
'@

# The sign-in as Grably keeps it: DPAPI for this Windows user, with Grably's entropy (YouTubeTokenStore).
New-Item -ItemType Directory -Force "$runHome\local" | Out-Null
$signIn = '{"refreshToken":"' + $refreshToken + '","channelId":"UCgrablyFakeChannel","channelTitle":"Grably Test Channel"}'
$entropy = [Text.Encoding]::UTF8.GetBytes('Grably YouTube sign-in v1')
$protected = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($signIn), $entropy, 'CurrentUser')
[IO.File]::WriteAllBytes("$runHome\local\youtube-token.bin", $protected)

$ffmpeg = Join-Path (Split-Path $DevCli) 'ffmpeg\ffmpeg.exe'
$ffprobe = Join-Path (Split-Path $DevCli) 'ffmpeg\ffprobe.exe'
$received = "$runHome\received.mkv"
$calls = "$runHome\google-calls.txt"
$server = Start-Process $ffmpeg -PassThru -WindowStyle Hidden -ArgumentList @(
    '-hide_banner', '-loglevel', 'error', '-listen', '1', '-f', 'flv', '-i', "rtmp://127.0.0.1:$rtmpPort/live/$key", '-c', 'copy', '-f', 'matroska', '-y', "`"$received`"")
$google = Start-Process $DevCli -PassThru -WindowStyle Hidden -RedirectStandardOutput "$runHome\fake-youtube.txt" -ArgumentList @(
    'fake-youtube', '--port', "$googlePort", '--rtmp-port', "$rtmpPort", '--key', $key, '--live-after', '2', '--log', "`"$calls`"")
$env:GRABLY_GOOGLE_ENDPOINTS = "http://127.0.0.1:$googlePort/"
$videos = "$runHome\Videos\Grably"

$primary = & $DevCli monitors | Select-String 'monitor \d+\s+(-?\d+),(-?\d+) (\d+)x(\d+).*primary'
$m = $primary.Matches[0].Groups
$point = '{0},{1}' -f ([int]$m[1].Value + 40), ([int]$m[2].Value + 40)

$app = $null
try {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not ((Test-Path "$runHome\fake-youtube.txt") -and (Get-Content "$runHome\fake-youtube.txt" -Raw) -match 'READY') -and $clock.Elapsed.TotalSeconds -lt 10) {
        Start-Sleep -Milliseconds 200
    }

    Check ((Get-Content "$runHome\fake-youtube.txt" -Raw) -match 'READY') 'the fake Google is serving'
    $app = Start-Grably
    & $DevCli send-keys 'Ctrl+Alt+Shift+F21' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    & $DevCli mouse click $point --require-window 'Grably capture' | Out-Null
    Check (Test-WindowVisible 'Grably: ready to go live' 5).Visible 'the pre-live bar opens, signed in, with no browser'
    Send-KeysTo 'Enter' 'Grably: ready to go live' | Out-Null
    Check (Test-WindowVisible 'Grably live' 10).Visible 'after the countdown the live control bar shows'

    $logFile = { (Get-ChildItem "$runHome\local\logs\*.log" | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n" }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not ((& $logFile) -match 'The broadcast is live on YouTube') -and $clock.Elapsed.TotalSeconds -lt 30) {
        Start-Sleep -Milliseconds 500
    }

    $log = & $logFile
    Check ($log -match 'The broadcast is live on YouTube') 'the log says YouTube reports the broadcast live'
    Check ($log -match 'The stream is live') 'the log says the stream itself is live'
    Start-Sleep -Seconds 4
    & $DevCli send-keys 'Ctrl+Alt+Shift+F21' | Out-Null

    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not ((Test-Path $calls) -and (Get-Content $calls -Raw) -match 'transition complete') -and $clock.Elapsed.TotalSeconds -lt 40) {
        Start-Sleep -Milliseconds 500
    }

    $made = if (Test-Path $calls) { Get-Content $calls -Raw } else { '' }
    Check ($made -match 'POST /token refresh_token') 'Grably got an access token from the saved sign-in'
    Check ($made -match 'POST /youtube/v3/liveBroadcasts\s') 'a broadcast was created'
    Check ($made -match 'POST /youtube/v3/liveBroadcasts/bind') 'it was bound to the stream'
    Check ($made -match 'transition complete') 'ending the stream completed the broadcast'

    if (-not $server.WaitForExit(15000)) { Stop-Process -Id $server.Id -Force }
    Check ((Test-Path $received) -and (Get-Item $received).Length -gt 0) 'the server at the address YouTube gave received the stream'
    if (Test-Path $received) {
        $info = & $ffprobe -v error -show_entries 'stream=codec_type,codec_name,height:format=duration' -of json $received | ConvertFrom-Json
        $duration = [double]$info.format.duration
        Check ($duration -gt 6) "the stream lasted until it was ended ($([math]::Round($duration, 2)) s)"
        Check (@($info.streams | Where-Object { $_.codec_type -eq 'video' -and $_.codec_name -eq 'h264' -and $_.height -le 720 }).Count -eq 1) 'it is H.264 at 720p or less (the chosen quality)'
        Check (@($info.streams | Where-Object { $_.codec_type -eq 'audio' -and $_.codec_name -eq 'aac' }).Count -eq 1) 'it has AAC sound'
    }

    Start-Sleep -Seconds 2
    Check (@(Get-ChildItem $videos -Filter *.mp4 -ErrorAction SilentlyContinue).Count -eq 0) 'no recording was kept, as chosen'
    $settingsText = Get-Content "$runHome\roaming\settings.json" -Raw
    $logText = & $logFile
    foreach ($secret in @($key, $refreshToken, 'fake-access-', 'grably-fake-secret')) {
        Check (-not $settingsText.Contains($secret) -and -not $logText.Contains($secret)) "'$($secret.Substring(0, 8))...' is in neither settings.json nor the log"
    }
}
finally {
    if ($app) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue }
    if (-not $server.HasExited) { Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue }
    if (-not $google.HasExited) { Stop-Process -Id $google.Id -Force -ErrorAction SilentlyContinue }
    Remove-Item Env:GRABLY_GOOGLE_ENDPOINTS -ErrorAction SilentlyContinue
    Restore-GrablyHome
}

Show-LogProblems $runHome
Complete-Run $runHome -Keep:$Keep
