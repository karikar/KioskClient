<#
.SYNOPSIS
    KIOSK Windows telepítő (rendszergazdaként futtasd).

.DESCRIPTION
    - a programot a "C:\Program Files\KioskClient" mappába másolja;
    - létrehozza az adatmappát (C:\ProgramData\KioskClient), a felhasználóknak
      írásjoggal (allowlist gyorsítótár, napló, dokumentumok);
    - bejelentkezéskor induló ütemezett feladatot készít ("KioskClient");
    - Start menü parancsikont tesz fel (KIOSK, KIOSK admin).

    Frissítéskor ugyanígy futtasd: a beállítások (config.json, PIN, token)
    megmaradnak.

.PARAMETER KioskUser
    Csak ennek a felhasználónak induljon automatikusan (pl. "kiosk").
    Üresen hagyva minden felhasználó bejelentkezésekor indul.

.PARAMETER NoAutostart
    Ne legyen automatikus indítás (csak a Start menüből indítható).

.PARAMETER NoUpdate
    Ne frissüljön magától (a "Frissítés most" gomb az admin felületen ettől
    még működik).

.PARAMETER UpdateWindow
    Karbantartási ablak az automatikus frissítéshez, pl. "02-05"
    (02:00–04:59). Üresen hagyva bármikor települhet (a kiosk ilyenkor
    néhány másodpercre újraindul).

.PARAMETER UpdateIntervalMinutes
    Milyen gyakran keressen új verziót (perc, alapból 60).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\install.ps1 -KioskUser kiosk
#>
[CmdletBinding()]
param(
    [string]$KioskUser = "",
    [string]$InstallDir = "$env:ProgramFiles\KioskClient",
    [switch]$NoAutostart,
    [switch]$NoUpdate,
    [ValidatePattern('^$|^\d{1,2}-\d{1,2}$')]
    [string]$UpdateWindow = "",
    [ValidateRange(15, 1440)]
    [int]$UpdateIntervalMinutes = 60,
    [string]$UpdateOwner = "karikar",
    [string]$UpdateRepo = "KioskClient"
)

$ErrorActionPreference = "Stop"
$TaskName = "KioskClient"
$UpdateTaskName = "KioskClient-Update"
$DataDir = Join-Path $env:ProgramData "KioskClient"
$Exe = Join-Path $InstallDir "KioskClient.exe"

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Rendszergazdaként futtasd (jobb klikk -> Futtatás rendszergazdaként)."
}

$source = $PSScriptRoot
if (-not (Test-Path (Join-Path $source "KioskClient.exe"))) {
    throw "A KioskClient.exe nem található ebben a mappában: $source"
}

# --- WebView2 Runtime ---------------------------------------------------------
$wv2Keys = @(
    "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
    "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
)
$wv2 = $wv2Keys | ForEach-Object { (Get-ItemProperty $_ -ErrorAction SilentlyContinue).pv } | Where-Object { $_ -and $_ -ne "0.0.0.0" } | Select-Object -First 1
if ($wv2) {
    Write-Host "WebView2 Runtime: $wv2"
} else {
    Write-Warning "A Microsoft Edge WebView2 Runtime nincs telepítve. Windows 11-en alapból megvan; Windows 10-en töltsd le: https://go.microsoft.com/fwlink/p/?LinkId=2124703"
}

# --- futó példány leállítása (frissítés) --------------------------------------
Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue | Stop-ScheduledTask -ErrorAction SilentlyContinue
Get-ScheduledTask -TaskName $UpdateTaskName -ErrorAction SilentlyContinue | Stop-ScheduledTask -ErrorAction SilentlyContinue
Get-Process -Name "KioskClient" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

# --- fájlok -------------------------------------------------------------------
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Get-ChildItem -Path $source -File | Where-Object { $_.Extension -notin ".zip", ".sha256" -and $_.Name -ne "update.json" } |
    Copy-Item -Destination $InstallDir -Force
Get-ChildItem -Path $InstallDir -Filter "*.old-*" -File | Remove-Item -Force -ErrorAction SilentlyContinue
Write-Host "Program: $InstallDir"

# Önfrissítés forrása: a programmappában (csak rendszergazda írhatja), nem a
# felhasználók által írható adatmappában – a frissítő SYSTEM-ként fut.
$updateJson = [ordered]@{
    enabled = (-not $NoUpdate)
    owner   = $UpdateOwner
    repo    = $UpdateRepo
    window  = $UpdateWindow
} | ConvertTo-Json
[IO.File]::WriteAllText((Join-Path $InstallDir "update.json"), $updateJson, (New-Object Text.UTF8Encoding $false))

# Adatmappa: a felhasználók írhatják (a kiosk normál felhasználóként fut).
New-Item -ItemType Directory -Force -Path $DataDir, (Join-Path $DataDir "docs") | Out-Null
& icacls.exe $DataDir /grant "*S-1-5-32-545:(OI)(CI)M" /T /Q | Out-Null
Write-Host "Adatok:  $DataDir"

# --- Start menü ---------------------------------------------------------------
$startMenu = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs"
$shell = New-Object -ComObject WScript.Shell
foreach ($item in @(@{ Name = "KIOSK"; Args = "" }, @{ Name = "KIOSK admin"; Args = "--admin" })) {
    $lnk = $shell.CreateShortcut((Join-Path $startMenu "$($item.Name).lnk"))
    $lnk.TargetPath = $Exe
    $lnk.Arguments = $item.Args
    $lnk.WorkingDirectory = $InstallDir
    $lnk.Save()
}

# --- automatikus indítás --------------------------------------------------------
Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
if (-not $NoAutostart) {
    $action = New-ScheduledTaskAction -Execute $Exe -WorkingDirectory $InstallDir
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew `
        -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
    if ($KioskUser) {
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $KioskUser
        $taskPrincipal = New-ScheduledTaskPrincipal -UserId $KioskUser -LogonType Interactive -RunLevel Limited
    } else {
        $trigger = New-ScheduledTaskTrigger -AtLogOn
        $taskPrincipal = New-ScheduledTaskPrincipal -GroupId "S-1-5-32-545" -RunLevel Limited
    }
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings `
        -Principal $taskPrincipal -Description "KIOSK böngésző – automatikus indítás bejelentkezéskor" | Out-Null
    $who = if ($KioskUser) { $KioskUser } else { "minden felhasználó" }
    Write-Host "Automatikus indítás: bejelentkezéskor ($who)"
}

# --- önfrissítés (SYSTEM) -----------------------------------------------------
# Indításkor (10 perc késleltetéssel) és utána $UpdateIntervalMinutes percenként.
# A -NoUpdate esetén is létrejön, mert az admin "Frissítés most" gombja ezt
# indítja; ilyenkor a program csak kérésre frissít.
Unregister-ScheduledTask -TaskName $UpdateTaskName -Confirm:$false -ErrorAction SilentlyContinue
$updAction = New-ScheduledTaskAction -Execute $Exe -Argument "--self-update" -WorkingDirectory $InstallDir
$updTriggers = @(
    (New-ScheduledTaskTrigger -AtStartup),
    (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(5) -RepetitionInterval (New-TimeSpan -Minutes $UpdateIntervalMinutes))
)
$updTriggers[0].Delay = "PT10M"
$updSettings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
    -ExecutionTimeLimit (New-TimeSpan -Minutes 30) -MultipleInstances IgnoreNew
$updPrincipal = New-ScheduledTaskPrincipal -UserId "NT AUTHORITY\SYSTEM" -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName $UpdateTaskName -Action $updAction -Trigger $updTriggers -Settings $updSettings `
    -Principal $updPrincipal -Description "KIOSK – program önfrissítés GitHub Release-ből" | Out-Null

# A bejelentkezett felhasználók elindíthatják (admin "Frissítés most"), de nem módosíthatják.
$svc = New-Object -ComObject Schedule.Service
$svc.Connect()
$svc.GetFolder("\").GetTask($UpdateTaskName).SetSecurityDescriptor("D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;AU)", 0)
$mode = if ($NoUpdate) { "csak kérésre (admin: Frissítés most)" } else { "$UpdateIntervalMinutes percenként" }
if ($UpdateWindow) { $mode += ", karbantartási ablak: $UpdateWindow" }
Write-Host "Önfrissítés: $mode ($UpdateOwner/$UpdateRepo)"

$version = (Get-Item $Exe).VersionInfo.ProductVersion
Write-Host ""
Write-Host "Kész: KIOSK $version telepítve." -ForegroundColor Green
if (-not (Test-Path (Join-Path $DataDir "config.json"))) {
    Write-Host "Első indításkor a beállító ablak kéri a GitHub adatokat és az admin PIN-t."
}
Write-Host "Admin felület futás közben: Ctrl+Alt+A (PIN)."
