<#
.SYNOPSIS
    KIOSK Windows eltávolító (rendszergazdaként futtasd).

.PARAMETER Purge
    Az adatmappát (C:\ProgramData\KioskClient: beállítások, PIN, token,
    allowlist, napló, dokumentumok) is törli.
#>
[CmdletBinding()]
param(
    [string]$InstallDir = "$env:ProgramFiles\KioskClient",
    [switch]$Purge
)

$ErrorActionPreference = "Stop"
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Rendszergazdaként futtasd."
}

Get-ScheduledTask -TaskName "KioskClient" -ErrorAction SilentlyContinue | Stop-ScheduledTask -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName "KioskClient" -Confirm:$false -ErrorAction SilentlyContinue
Get-ScheduledTask -TaskName "KioskClient-Update" -ErrorAction SilentlyContinue | Stop-ScheduledTask -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName "KioskClient-Update" -Confirm:$false -ErrorAction SilentlyContinue
Get-Process -Name "KioskClient" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

$startMenu = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs"
Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $startMenu "KIOSK.lnk"), (Join-Path $startMenu "KIOSK admin.lnk")

if (Test-Path $InstallDir) {
    Remove-Item -Recurse -Force $InstallDir
}
Write-Host "A program eltávolítva: $InstallDir"

$dataDir = Join-Path $env:ProgramData "KioskClient"
if ($Purge) {
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $dataDir
    Write-Host "Az adatok is törölve: $dataDir"
} else {
    Write-Host "Az adatok megmaradtak: $dataDir (teljes törlés: -Purge)"
}
Write-Host "A felhasználók böngészőprofilja: %LOCALAPPDATA%\KioskClient (felhasználónként, kézzel törölhető)."
