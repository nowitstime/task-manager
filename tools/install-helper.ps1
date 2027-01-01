# Installs the optional helper, for CPU temperature and for each app's network and drive use. Windows asks for permission once.
#   install-helper.ps1            install, or update after a new build
#   install-helper.ps1 -NoTemperature    without the sensor driver, so no CPU temperature
#   install-helper.ps1 -Remove    take the helper out again
# It installs:
#   - PawnIO, a signed sensor driver (https://pawnio.eu), through winget, which checks the file's hash
#   - our helper, a Windows service that only sends those readings to your account and accepts no requests
param([switch]$Remove, [switch]$NoTemperature, [string]$Account)
$ErrorActionPreference = 'Stop'
$service = 'BetterTaskManagerHelper'
$from = "$PSScriptRoot\..\app\Helper"
$to = "$env:ProgramFiles\Better Task Manager\Helper"

$me = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $Account) { $Account = $me.User.Value }
if (-not (New-Object Security.Principal.WindowsPrincipal $me).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    # The account is passed on, because the permission prompt may be answered with a different one.
    $again = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Account $Account"
    if ($Remove) { $again += ' -Remove' }
    if ($NoTemperature) { $again += ' -NoTemperature' }
    Start-Process powershell -Verb RunAs -ArgumentList $again
    return
}

try {
    if ($Account -notmatch '^S-1-[0-9-]+$') { throw 'That is not an account.' }
    if (Get-Service $service -ErrorAction SilentlyContinue) {
        Stop-Service $service -Force
        & sc.exe delete $service | Out-Null
        Start-Sleep 1
    }
    if (Test-Path $to) { Remove-Item $to -Recurse -Force }
    if ($Remove) {
        Write-Host 'The helper is gone. The driver stays, in case another program uses it.'
        Write-Host 'To remove it too: winget uninstall --id namazso.PawnIO'
    }
    else {
        if (-not (Test-Path "$from\Helper.exe")) { throw 'Run build.ps1 first.' }
        if (-not $NoTemperature) { & winget list --id namazso.PawnIO --exact --accept-source-agreements | Out-Null }
        if (-not $NoTemperature -and $LASTEXITCODE -ne 0) {
            Write-Host 'Installing the PawnIO driver...'
            & winget install --id namazso.PawnIO --exact --version 2.2.0 --silent --accept-source-agreements --accept-package-agreements
            if ($LASTEXITCODE -ne 0) { throw "The driver could not be installed (code $LASTEXITCODE)." }
        }
        New-Item -ItemType Directory -Force $to | Out-Null
        Copy-Item "$from\*" $to -Recurse
        & "$to\Helper.exe" --once
        if ($LASTEXITCODE -ne 0) { Write-Host 'Something above could not be read. If it is the temperature, Windows may need a restart first.' -ForegroundColor Yellow }
        New-Service $service -BinaryPathName "`"$to\Helper.exe`" --service $Account" -DisplayName 'Better Task Manager helper' `
            -Description 'Reads the CPU temperature, and how much each app uses the network and drives, for Better Task Manager.' -StartupType Automatic | Out-Null
        Start-Service $service
        Write-Host 'Done. The window shows the new readings within about 10 seconds.' -ForegroundColor Green
    }
}
catch { Write-Host "It didn't work: $_" -ForegroundColor Red }
Read-Host 'Press Enter to close'
