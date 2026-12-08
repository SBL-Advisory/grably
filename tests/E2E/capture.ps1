# Screenshot capture end to end: full screen, window, region (across monitors), clipboard, every way to cancel, the
# colour picker and the ruler, and a delayed region capture (pick the area first, then the countdown, then the picture).
param([switch]$Keep)
. "$PSScriptRoot\Common.ps1"

$runHome = New-GrablyHome 'capture' @'
{ "hotkeys": {
    "captureRegion": "Ctrl+Alt+Shift+F18",
    "captureActiveWindow": "Ctrl+Alt+Shift+F19",
    "captureFullScreen": "Ctrl+Alt+Shift+F17",
    "pickColour": "Ctrl+Alt+Shift+F16",
    "measure": "Ctrl+Alt+Shift+F15" },
  "screenshot": { "afterCapture": "copyAndSave" } }
'@
$shots = "$runHome\Pictures\Grably"
$monitors = & $DevCli monitors
$monitors | ForEach-Object { Write-Output "INFO $_" }

# Drag across the seam between the first two monitors if there are two side by side, else inside the primary.
$region = @{ From = '200,100'; To = '599,399'; Size = '400x300' }
$left = $monitors | Select-String 'monitor 0  (-?\d+),(-?\d+) (\d+)x(\d+)'
if ($left -and ($monitors | Select-String 'monitor 1').Count -gt 0) {
    $m = $left.Matches[0].Groups
    $seam = [int]$m[1].Value + [int]$m[3].Value
    $region = @{ From = "$($seam - 200),100"; To = "$($seam + 199),399"; Size = '400x300' }
}

$app = Start-Grably
try {
    $before = Get-PngCount $shots
    & $DevCli send-keys 'Ctrl+Alt+Shift+F17' | Out-Null
    $file = Wait-NewPng $shots $before
    Check ($null -ne $file) "full-screen capture saved $(if ($file) { Get-ImageSize $file.FullName })"

    $before = Get-PngCount $shots
    $foregroundApp = Get-ForegroundProcessName # the window the capture takes, before the keys go
    & $DevCli send-keys 'Ctrl+Alt+Shift+F19' | Out-Null
    $file = Wait-NewPng $shots $before
    Check ($null -ne $file) "window capture saved $(if ($file) { Get-ImageSize $file.FullName })"
    if ($file -and $foregroundApp) {
        $listed = & $DevCli library --expect-file $file.FullName --expect-app $foregroundApp | Select-Object -Last 1
        Check ($listed -like 'PASS*') "the window capture is in the library as coming from $foregroundApp"
    }

    $before = Get-PngCount $shots
    & $DevCli send-keys 'Ctrl+Alt+Shift+F18' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    & $DevCli mouse drag $region.From $region.To --require-window 'Grably capture' | Out-Null
    $file = Wait-NewPng $shots $before
    $size = if ($file) { Get-ImageSize $file.FullName } else { 'none' }
    Check ($size -eq $region.Size) "region $($region.From) to $($region.To) is exactly $($region.Size) (got $size)"
    if ($file) {
        $listed = & $DevCli library --expect-file $file.FullName | Select-Object -Last 1
        Check ($listed -like 'PASS*') 'the region capture is in the library'
    }
    $clip = [System.Windows.Forms.Clipboard]::GetImage()
    Check ($clip -and "$($clip.Width)x$($clip.Height)" -eq $region.Size) 'clipboard holds the region'
    if ($clip) { $clip.Dispose() }

    foreach ($cancel in 'Esc', 'right-click', 'Alt+F4') {
        $before = Get-PngCount $shots
        & $DevCli send-keys 'Ctrl+Alt+Shift+F18' | Out-Null
        & $DevCli wait-window 'Grably capture' 5 | Out-Null
        Start-Sleep -Milliseconds 300
        if ($cancel -eq 'right-click') { & $DevCli mouse rightclick '300,300' --require-window 'Grably capture' | Out-Null }
        else { Send-KeysTo $cancel 'Grably capture' | Out-Null }
        Start-Sleep -Seconds 1
        Check (-not (Test-WindowVisible 'Grably capture').Visible) "$cancel closes the overlay"
        Check ((Get-PngCount $shots) -eq $before) "$cancel saves nothing"
    }

    $before = Get-PngCount $shots
    & $DevCli send-keys 'Ctrl+Alt+Shift+F18' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    & $DevCli mouse drag '100,100' '163,147' --require-window 'Grably capture' | Out-Null
    $file = Wait-NewPng $shots $before
    Check ($file -and (Get-ImageSize $file.FullName) -eq '64x48') 'a capture after the cancels still works'

    # The colour picker: a click copies the colour under it (hex by default) and closes the overlay; nothing is saved.
    $before = Get-PngCount $shots
    [System.Windows.Forms.Clipboard]::SetText('nothing yet')
    & $DevCli send-keys 'Ctrl+Alt+Shift+F16' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    Start-Sleep -Milliseconds 300
    & $DevCli mouse click '300,300' --require-window 'Grably capture' | Out-Null
    Start-Sleep -Seconds 1
    $picked = [System.Windows.Forms.Clipboard]::GetText()
    Check ($picked -match '^#[0-9A-F]{6}$') "Pick a colour copies the colour under the click (got '$picked')"
    Check (-not (Test-WindowVisible 'Grably capture').Visible) 'Pick a colour closes after the click'
    Check ((Get-PngCount $shots) -eq $before) 'Pick a colour saves nothing'

    # The ruler: drag an area, Enter copies its size.
    [System.Windows.Forms.Clipboard]::SetText('nothing yet')
    & $DevCli send-keys 'Ctrl+Alt+Shift+F15' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    Start-Sleep -Milliseconds 300
    & $DevCli mouse drag '300,300' '499,399' --require-window 'Grably capture' | Out-Null
    Start-Sleep -Milliseconds 300
    Send-KeysTo 'Enter' 'Grably capture' | Out-Null
    Start-Sleep -Seconds 1
    $measured = [System.Windows.Forms.Clipboard]::GetText()
    Check ($measured -match '^200 \D+ 100$') "Measure copies the dragged size (got '$measured')"
    Check (-not (Test-WindowVisible 'Grably capture').Visible) 'Measure closes after Enter'
    Check ((Get-PngCount $shots) -eq $before) 'Measure saves nothing'

    # With a delay: the overlay comes at once, the countdown only after the area is picked, then the picture.
    Stop-Process -Id $app.Id -Force
    $settingsFile = "$runHome\roaming\settings.json"
    $json = Get-Content -Raw $settingsFile | ConvertFrom-Json
    $json.screenshot | Add-Member -Force -NotePropertyName delaySeconds -NotePropertyValue 2
    Set-Content -Encoding utf8 $settingsFile ($json | ConvertTo-Json -Depth 20)
    $app = Start-Grably

    $before = Get-PngCount $shots
    & $DevCli send-keys 'Ctrl+Alt+Shift+F18' | Out-Null
    Check (Test-WindowVisible 'Grably capture' 1.5).Visible 'with a delay the overlay still opens at once'
    Check (-not (Test-WindowVisible 'Grably countdown').Visible) 'no countdown before the area is picked'
    & $DevCli mouse drag '120,110' '319,259' --require-window 'Grably capture' | Out-Null
    Check (Test-WindowVisible 'Grably countdown' 1.5).Visible 'the countdown starts after the area is picked'
    Check ((Get-PngCount $shots) -eq $before) 'nothing is saved during the countdown'
    $file = Wait-NewPng $shots $before 6
    Check ($file -and (Get-ImageSize $file.FullName) -eq '200x150') "after the countdown the picked area is saved ($(if ($file) { Get-ImageSize $file.FullName } else { 'none' }))"

    $before = Get-PngCount $shots
    & $DevCli send-keys 'Ctrl+Alt+Shift+F18' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    & $DevCli mouse drag '120,110' '319,259' --require-window 'Grably capture' | Out-Null
    & $DevCli wait-window 'Grably countdown' 2 | Out-Null
    & $DevCli send-keys 'Esc' | Out-Null
    Start-Sleep -Seconds 3
    Check ((Get-PngCount $shots) -eq $before) 'Esc during the countdown saves nothing'
}
finally {
    Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
    Restore-GrablyHome
}

Show-LogProblems $runHome
Complete-Run $runHome -Keep:$Keep
