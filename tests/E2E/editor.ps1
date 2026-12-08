# Annotation editor end to end: capture opens the editor, a drawn arrow is saved, the project re-renders and reopens.
# The editor is found by the capture's file name in its title, never by " - Grably" alone: other windows (VS Code
# open on a folder named grably) end in "- grably" too, and the mouse and keys meant for the editor must never go to
# them. It must open inside one monitor (#88).
param([switch]$Keep)
. "$PSScriptRoot\Common.ps1"

$runHome = New-GrablyHome 'editor' '{ "hotkeys": { "captureRegion": "Ctrl+Alt+Shift+F18" } }'
$shots = "$runHome\Pictures\Grably"

function Get-RedCount([string]$Path) {
    $bitmap = [System.Drawing.Bitmap]::FromFile($Path)
    try {
        $n = 0
        for ($y = 0; $y -lt $bitmap.Height; $y += 2) {
            for ($x = 0; $x -lt $bitmap.Width; $x += 2) {
                $c = $bitmap.GetPixel($x, $y)
                if ($c.R -gt 200 -and $c.G -lt 70 -and $c.B -lt 80) { $n++ }
            }
        }
        $n
    } finally { $bitmap.Dispose() }
}

$app = Start-Grably
try {
    & $DevCli send-keys 'Ctrl+Alt+Shift+F18' | Out-Null
    & $DevCli wait-window 'Grably capture' 5 | Out-Null
    & $DevCli mouse drag '200,200' '799,599' --require-window 'Grably capture' | Out-Null
    $capture = Wait-NewPng $shots 0 8
    if (-not $capture) { throw 'The capture was not saved.' }
    Check ((Get-ImageSize $capture.FullName) -eq '600x400') 'the capture is the dragged 600x400'
    $editor = Test-WindowVisible "$($capture.Name) - Grably" 8
    Check $editor.Visible 'the capture opens the editor'
    $redBefore = Get-RedCount $capture.FullName

    # Draw an arrow across the image, then save. The canvas sits between the tool rail and the wider inspector, so
    # its middle is a little left of the window's; the arrow around the window's middle is still on the picture.
    if ($editor.Line -notmatch 'at (-?\d+),(-?\d+) (\d+)x(\d+)') { throw 'Could not find the editor window.' }
    $ex = [int]$Matches[1]; $ey = [int]$Matches[2]; $ew = [int]$Matches[3]; $eh = [int]$Matches[4]
    $inside = & $DevCli monitors | Select-String 'work (-?\d+),(-?\d+) (\d+)x(\d+)' | Where-Object {
        $g = $_.Matches[0].Groups
        $ex -ge [int]$g[1].Value -and $ey -ge [int]$g[2].Value -and
            $ex + $ew -le [int]$g[1].Value + [int]$g[3].Value -and $ey + $eh -le [int]$g[2].Value + [int]$g[4].Value
    }
    Check ($null -ne $inside) "the editor opens inside one monitor's work area ($ex,$ey ${ew}x$eh)"
    # An edit adds a dot to the title, so from here any title holding the file name is the editor.
    $named = "*$($capture.Name)"
    $x = $ex + [int]($ew / 2)
    $y = $ey + 160 + [int](($eh - 210) / 2)
    & $DevCli mouse drag "$($x - 120),$($y - 40)" "$($x + 100),$($y + 40)" --require-window $named | Out-Null
    Start-Sleep -Milliseconds 500
    Send-KeysTo 'Ctrl+S' $named | Out-Null
    Start-Sleep -Seconds 1
    $redAfter = Get-RedCount $capture.FullName
    Check ($redAfter -gt $redBefore + 100) "the arrow is saved into the PNG (red pixels $redBefore -> $redAfter)"

    $project = Get-ChildItem "$runHome\local\projects" -Filter *.grably -ErrorAction SilentlyContinue | Select-Object -First 1
    Check ($null -ne $project) 'saving creates a project'
    if ($project) {
        $listing = & $DevCli project $project.FullName
        Check (($listing | Select-String 'LineItem').Count -eq 1) 'the project holds the arrow'
        & $DevCli render $project.FullName --out "$runHome\rerender.png" | Out-Null
        Check ((Get-FileHash $capture.FullName).Hash -eq (Get-FileHash "$runHome\rerender.png").Hash) 'the project re-renders byte-identically'
        $listed = & $DevCli library --expect-file $capture.FullName --editable | Select-Object -Last 1
        Check ($listed -like 'PASS*') 'the library item links the saved project, so it reopens editable'
    }

    Send-KeysTo 'Alt+F4' $named | Out-Null
    Start-Sleep -Seconds 1
    Check (-not (Test-WindowVisible $capture.Name -Contains).Visible) 'a saved editor closes without a prompt'

    if ($project) {
        Start-Process $GrablyExe -ArgumentList "`"$($project.FullName)`"" -Wait
        Check (Test-WindowVisible $capture.Name 8 -Contains).Visible 'Grably.exe <project> reopens it in the running app'
        # No Alt+F4 here: the "Saved" toast can hold the foreground, and the app is stopped below anyway.
    }
}
finally {
    Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
    Restore-GrablyHome
}

Show-LogProblems $runHome
Complete-Run $runHome -Keep:$Keep
