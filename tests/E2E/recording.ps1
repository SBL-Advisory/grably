# Recording end to end: the Record hotkey, a click on a screen in the overlay, Enter in the pre-record bar, the
# countdown, about five seconds of recording with the PC's sound, the Stop hotkey, then the saved MP4, the library
# and the trim editor opening on it.
param([switch]$Keep)
. "$PSScriptRoot\Common.ps1"

$runHome = New-GrablyHome 'recording' @'
{ "hotkeys": {
    "captureRegion": "",
    "captureActiveWindow": "",
    "captureFullScreen": "",
    "toggleRecording": "Ctrl+Alt+Shift+F22",
    "pauseRecording": "Ctrl+Alt+Shift+F23" },
  "recording": { "recordSystemAudio": true, "recordMicrophone": false, "showCountdown": true, "frameRate": 30 } }
'@
$videos = "$runHome\Videos\Grably"
$ffprobe = Join-Path (Split-Path $DevCli) 'ffmpeg\ffprobe.exe'

# A point on the primary monitor away from the taskbar: clicking empty space there records that whole screen.
$primary = & $DevCli monitors | Select-String 'monitor \d+\s+(-?\d+),(-?\d+) (\d+)x(\d+).*primary'
$m = $primary.Matches[0].Groups
$point = '{0},{1}' -f ([int]$m[1].Value + 40), ([int]$m[2].Value + 40)

$app = Start-Grably
try {
    & $DevCli send-keys 'Ctrl+Alt+Shift+F22' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    & $DevCli mouse click $point --require-window 'Grably capture' | Out-Null
    Check (Test-WindowVisible 'Grably: ready to record' 5).Visible 'the pre-record bar opens'
    Send-KeysTo 'Enter' 'Grably: ready to record' | Out-Null
    Check (Test-WindowVisible 'Grably recording' 8).Visible 'after the countdown the control bar shows'
    Start-Sleep -Seconds 3
    & $DevCli send-keys 'Ctrl+Alt+Shift+F23' | Out-Null # pause for two seconds: not part of the video
    Start-Sleep -Seconds 2
    & $DevCli send-keys 'Ctrl+Alt+Shift+F23' | Out-Null
    Start-Sleep -Seconds 2
    & $DevCli send-keys 'Ctrl+Alt+Shift+F22' | Out-Null

    $clock = [Diagnostics.Stopwatch]::StartNew()
    $video = $null
    while (-not $video -and $clock.Elapsed.TotalSeconds -lt 60) {
        Start-Sleep -Milliseconds 500
        $video = Get-ChildItem $videos -Filter *.mp4 -ErrorAction SilentlyContinue | Select-Object -First 1
    }

    Check ($null -ne $video) 'the recording is saved as an MP4'
    if ($video) {
        Start-Sleep -Seconds 2
        $info = & $ffprobe -v error -show_entries 'stream=codec_type,codec_name:format=duration' -of json $video.FullName | ConvertFrom-Json
        $duration = [double]$info.format.duration
        Check ($duration -gt 4 -and $duration -lt 6.5) "it lasts about five seconds without the pause ($([math]::Round($duration, 2)) s)"
        Check (@($info.streams | Where-Object codec_type -eq 'video').Count -eq 1) 'it has a video stream'
        Check (@($info.streams | Where-Object { $_.codec_type -eq 'audio' -and $_.codec_name -eq 'aac' }).Count -eq 1) 'it has the PC sound as AAC'
        $listed = & $DevCli library --expect-file $video.FullName | Select-Object -Last 1
        Check ($listed -like 'PASS*') 'the recording is in the library'
        $trim = & $DevCli wait-window "$($video.Name) - Grably trim" 10 | Select-Object -Last 1
        Check ($trim -like 'PASS*') 'the trim editor opens on it'
    }

    Check (@(Get-ChildItem "$runHome\local\sessions" -Directory -ErrorAction SilentlyContinue).Count -eq 0) 'the session folder is cleaned up'

    # A dragged area records exactly that area, even over a window (the trim editor just opened, or whatever is
    # there), never the whole window under it (#53). On a monitor with another scale than the main one when there
    # is one: the dashed outline must still sit just outside the area, not shrink by the ratio of the scales (#88).
    $monitors = & $DevCli monitors | Select-String 'monitor \d+\s+(-?\d+),(-?\d+) (\d+)x(\d+).*dpi (\d+)'
    $mainDpi = ($monitors | Where-Object { $_.Line -match 'primary' }).Matches[0].Groups[5].Value
    $other = $monitors | Where-Object { $_.Matches[0].Groups[5].Value -ne $mainDpi } | Select-Object -First 1
    $d = if ($other) { $other.Matches[0].Groups } else { $m }
    $cx = [int]$d[1].Value + [int]([int]$d[3].Value / 2)
    $cy = [int]$d[2].Value + [int]([int]$d[4].Value / 2)
    $from = '{0},{1}' -f ($cx - 200), ($cy - 150)
    $to = '{0},{1}' -f ($cx + 199), ($cy + 149)
    $before = @(Get-ChildItem $videos -Filter *.mp4 -ErrorAction SilentlyContinue | ForEach-Object Name)
    & $DevCli send-keys 'Ctrl+Alt+Shift+F22' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    & $DevCli mouse drag $from $to --require-window 'Grably capture' | Out-Null
    Check (Test-WindowVisible 'Grably: ready to record' 5).Visible 'a dragged area opens the pre-record bar'
    $outline = (Test-WindowVisible 'Grably recording area' 2).Line
    $wanted = '{0},{1} 408x308' -f ($cx - 204), ($cy - 154)
    Check ($outline -like "* at $wanted") "the dashed outline sits 4 px outside the area ($wanted; $outline)"
    Send-KeysTo 'Enter' 'Grably: ready to record' | Out-Null
    Check (Test-WindowVisible 'Grably recording' 8).Visible 'the area is being recorded'
    Start-Sleep -Seconds 2
    & $DevCli send-keys 'Ctrl+Alt+Shift+F22' | Out-Null

    $clock = [Diagnostics.Stopwatch]::StartNew()
    $area = $null
    while (-not $area -and $clock.Elapsed.TotalSeconds -lt 60) {
        Start-Sleep -Milliseconds 500
        $area = Get-ChildItem $videos -Filter *.mp4 -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Name } | Select-Object -First 1
    }

    Check ($null -ne $area) 'the area recording is saved'
    if ($area) {
        Start-Sleep -Seconds 2
        $size = & $ffprobe -v error -select_streams v:0 -show_entries 'stream=width,height' -of 'csv=p=0' $area.FullName
        Check ($size -eq '400,300') "the video is the dragged 400x300 area, not the window under it (got $size)"
    }
}
finally {
    Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
    Restore-GrablyHome
}

Show-LogProblems $runHome
Complete-Run $runHome -Keep:$Keep
