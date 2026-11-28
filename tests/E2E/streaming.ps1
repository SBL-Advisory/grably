# Going live end to end, against a local RTMP server (a second bundled ffmpeg) instead of YouTube: the Go live hotkey,
# a click on a screen in the overlay, Enter in the pre-live bar, the countdown, the live control bar, about eight
# seconds live, the Go live hotkey again to end it. Then: what the server received, the saved recording in the
# library, and that the stream key is in neither settings.json nor the log.
param([switch]$Keep)
. "$PSScriptRoot\Common.ps1"
Add-Type -AssemblyName System.Security

$key = 'e2e-test-key-5d1c'
$listener = New-Object System.Net.Sockets.TcpListener ([System.Net.IPAddress]::Loopback), 0
$listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()

$runHome = New-GrablyHome 'streaming' (@'
{ "hotkeys": {
    "captureRegion": "",
    "captureActiveWindow": "",
    "captureFullScreen": "",
    "toggleRecording": "Ctrl+Alt+Shift+F22",
    "pauseRecording": "Ctrl+Alt+Shift+F23",
    "goLive": "Ctrl+Alt+Shift+F21" },
  "recording": { "recordSystemAudio": true, "recordMicrophone": false, "showCountdown": true, "webcamEnabled": false },
  "streaming": { "server": "rtmp://127.0.0.1:PORT/live", "quality": "Hd720", "keepLocalCopy": true } }
'@).Replace('PORT', "$port")

# The key as Grably keeps it: DPAPI for this Windows user, with Grably's entropy (StreamKeyStore).
New-Item -ItemType Directory -Force "$runHome\local" | Out-Null
$entropy = [Text.Encoding]::UTF8.GetBytes('Grably live stream key v1')
$protected = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($key), $entropy, 'CurrentUser')
[IO.File]::WriteAllBytes("$runHome\local\stream-key.bin", $protected)

$ffmpeg = Join-Path (Split-Path $DevCli) 'ffmpeg\ffmpeg.exe'
$ffprobe = Join-Path (Split-Path $DevCli) 'ffmpeg\ffprobe.exe'
$received = "$runHome\received.mkv"
$server = Start-Process $ffmpeg -PassThru -WindowStyle Hidden -ArgumentList @(
    '-hide_banner', '-loglevel', 'error', '-listen', '1', '-f', 'flv', '-i', "rtmp://127.0.0.1:$port/live/$key", '-c', 'copy', '-f', 'matroska', '-y', "`"$received`"")
$videos = "$runHome\Videos\Grably"

$primary = & $DevCli monitors | Select-String 'monitor \d+\s+(-?\d+),(-?\d+) (\d+)x(\d+).*primary'
$m = $primary.Matches[0].Groups
$point = '{0},{1}' -f ([int]$m[1].Value + 40), ([int]$m[2].Value + 40)

$app = Start-Grably
try {
    & $DevCli send-keys 'Ctrl+Alt+Shift+F21' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    & $DevCli mouse click $point --require-window 'Grably capture' | Out-Null
    Check (Test-WindowVisible 'Grably: ready to go live' 5).Visible 'the pre-live bar opens'
    Send-KeysTo 'Enter' 'Grably: ready to go live' | Out-Null
    Check (Test-WindowVisible 'Grably live' 8).Visible 'after the countdown the live control bar shows'
    Start-Sleep -Seconds 8
    $log = Get-Content (Get-ChildItem "$runHome\local\logs\*.log").FullName -Raw
    Check ($log -match 'The stream is live') 'the log says the stream is live'
    & $DevCli send-keys 'Ctrl+Alt+Shift+F21' | Out-Null

    $clock = [Diagnostics.Stopwatch]::StartNew()
    $video = $null
    while (-not $video -and $clock.Elapsed.TotalSeconds -lt 60) {
        Start-Sleep -Milliseconds 500
        $video = Get-ChildItem $videos -Filter *.mp4 -ErrorAction SilentlyContinue | Select-Object -First 1
    }

    if (-not $server.WaitForExit(15000)) { Stop-Process -Id $server.Id -Force }
    Check ((Test-Path $received) -and (Get-Item $received).Length -gt 0) 'the server received the stream'
    if (Test-Path $received) {
        $info = & $ffprobe -v error -show_entries 'stream=codec_type,codec_name,height:format=duration' -of json $received | ConvertFrom-Json
        $duration = [double]$info.format.duration
        Check ($duration -gt 6) "the stream lasted about eight seconds ($([math]::Round($duration, 2)) s)"
        Check (@($info.streams | Where-Object { $_.codec_type -eq 'video' -and $_.codec_name -eq 'h264' -and $_.height -le 720 }).Count -eq 1) 'it is H.264 at 720p or less (the chosen quality)'
        Check (@($info.streams | Where-Object { $_.codec_type -eq 'audio' -and $_.codec_name -eq 'aac' }).Count -eq 1) 'it has AAC sound'
    }

    Check ($null -ne $video) 'the stream is also saved as a recording'
    if ($video) {
        Start-Sleep -Seconds 2
        $listed = & $DevCli library --expect-file $video.FullName | Select-Object -Last 1
        Check ($listed -like 'PASS*') 'the recording is in the library'
    }

    $settingsText = Get-Content "$runHome\roaming\settings.json" -Raw
    $logText = (Get-ChildItem "$runHome\local\logs\*.log" | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n"
    Check (-not $settingsText.Contains($key)) 'the stream key is not in settings.json'
    Check (-not $logText.Contains($key)) 'the stream key is not in the log'
}
finally {
    Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
    if (-not $server.HasExited) { Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue }
    Restore-GrablyHome
}

Show-LogProblems $runHome
Complete-Run $runHome -Keep:$Keep
