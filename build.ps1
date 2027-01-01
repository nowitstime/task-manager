# Builds everything into app\. A running monitor or window is closed first; start them again afterwards.
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$app = "$PSScriptRoot\app"
$running = Get-Process Monitor, BetterTaskManager, ShowApps, Probe -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" }
if ($running) {
    # The window goes first, because it restarts a monitor that has stopped.
    $running | Where-Object Name -ne 'Monitor' | ForEach-Object { $_.CloseMainWindow() | Out-Null; $_.WaitForExit(5000) | Out-Null }
    & "$app\Monitor.exe" --stop | Out-Null
    $running | ForEach-Object { if (-not $_.WaitForExit(5000)) { throw "$($_.Name) is still open. Close it and try again." } }
}
# The helper shares nothing with the rest, so it builds alongside. It has its own folder, because
# installing it copies that folder to Program Files.
$helper = Start-Process dotnet "publish `"$PSScriptRoot\src\Helper\Helper.csproj`" -c Release -o `"$app\Helper`" --nologo -v q" -NoNewWindow -PassThru
$null = $helper.Handle # keeps the exit code readable
foreach ($p in 'Tests', 'Monitor', 'Viewer', 'Probe', 'Window') {
    dotnet publish "$PSScriptRoot\src\$p\$p.csproj" -c Release -o $app --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Building $p failed" }
}
$helper.WaitForExit()
if ($helper.ExitCode -ne 0) { throw 'Building Helper failed' }
& "$app\Tests.exe"
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
