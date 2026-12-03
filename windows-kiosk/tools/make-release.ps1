<#
.SYNOPSIS
    Windows kiadási csomag: KioskClient-windows-<verzió>.zip (+ .sha256).

.DESCRIPTION
    Önálló (self-contained, .NET nélkül futó), egyfájlos x64 build, mellé az
    install.ps1, uninstall.ps1 és a README. A verzió a debian-kiosk/VERSION;
    ha -Tag meg van adva (pl. v1.7.0), annak egyeznie kell vele.

.EXAMPLE
    pwsh windows-kiosk/tools/make-release.ps1 -OutDir dist
#>
[CmdletBinding()]
param(
    [string]$OutDir = "dist",
    [string]$Tag = ""
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$repo = Resolve-Path (Join-Path $root "..")
$version = (Get-Content (Join-Path $repo "debian-kiosk/VERSION") -Raw).Trim()
if ($Tag -and $Tag -ne "v$version") {
    throw "A tag ($Tag) és a debian-kiosk/VERSION ($version) nem egyezik."
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = Resolve-Path $OutDir
$name = "KioskClient-windows-$version"
$stage = Join-Path $OutDir $name
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }

dotnet publish (Join-Path $root "src/KioskWin/KioskWin.csproj") -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -o $stage
if ($LASTEXITCODE -ne 0) { throw "dotnet publish hiba" }

Get-ChildItem $stage -Filter *.xml | Remove-Item -Force   # a WebView2 API-dokumentáció nem kell
Copy-Item (Join-Path $root "install.ps1"), (Join-Path $root "uninstall.ps1"), (Join-Path $root "README.md") $stage

$zip = Join-Path $OutDir "$name.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
Set-Content -Path "$zip.sha256" -Value "$hash  $name.zip" -Encoding ascii -NoNewline
Remove-Item -Recurse -Force $stage

Write-Host "Kész: $zip"
Write-Host "SHA-256: $hash"
