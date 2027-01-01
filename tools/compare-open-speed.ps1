# Times how fast Windows' Task Manager and Better Task Manager open, four times each.
# Task Manager runs as administrator, so a script can't close it: close it yourself each time it opens.
$ours = "$PSScriptRoot\..\app\BetterTaskManager.exe"
$results = "$PSScriptRoot\open-speed-results.txt"

function Measure-Window($name, $start) {
    $t = [Diagnostics.Stopwatch]::StartNew()
    & $start
    while ($t.Elapsed.TotalSeconds -lt 20) {
        foreach ($p in Get-Process $name -ErrorAction SilentlyContinue) { if ($p.MainWindowHandle -ne 0) { return $t.ElapsedMilliseconds } }
        Start-Sleep -Milliseconds 5
    }
    return $null
}
function Wait-Closed($name, $message) {
    $said = $false
    while (Get-Process $name -ErrorAction SilentlyContinue) {
        if (-not $said) { Write-Host $message -ForegroundColor Yellow; $said = $true }
        Start-Sleep -Milliseconds 300
    }
}

$theirs = @(); $mine = @()
Wait-Closed 'Taskmgr' 'Close Task Manager to begin.'
Get-Process BetterTaskManager -ErrorAction SilentlyContinue | ForEach-Object { $_.CloseMainWindow() | Out-Null; $_.WaitForExit(4000) | Out-Null }
foreach ($i in 1..4) {
    Start-Sleep 1
    $mine += Measure-Window 'BetterTaskManager' { Start-Process $ours }
    Start-Sleep -Milliseconds 700
    Get-Process BetterTaskManager -ErrorAction SilentlyContinue | ForEach-Object { $_.CloseMainWindow() | Out-Null; $_.WaitForExit(4000) | Out-Null }
    $theirs += Measure-Window 'Taskmgr' { Start-Process taskmgr }
    Write-Host ("Round {0} of 4: ours {1} ms, Task Manager {2} ms" -f $i, $mine[-1], $theirs[-1])
    Wait-Closed 'Taskmgr' '  Close Task Manager to continue.'
}
$text = "Time until the window appears, in milliseconds`r`nOurs:         $($mine -join ', ')`r`nTask Manager: $($theirs -join ', ')"
$text | Set-Content $results -Encoding utf8
Write-Host "`n$text"
Start-Process $ours
