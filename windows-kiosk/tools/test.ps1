<#
.SYNOPSIS
    A Windows kliens tesztjei (xUnit). A VS Code Run and Debug
    "🧪 KIOSK Windows: tesztek" konfigurációja ezt futtatja.

.PARAMETER Filter
    Csak a megadott tesztek, pl. -Filter AllowlistTests
#>
[CmdletBinding()]
param([string]$Filter = "")

$ErrorActionPreference = "Stop"
$sln = Join-Path $PSScriptRoot "..\KioskWin.slnx"
$dotnetArgs = @("test", $sln, "-nologo", "--logger", "console;verbosity=normal")
if ($Filter) { $dotnetArgs += @("--filter", $Filter) }

& dotnet @dotnetArgs
$code = $LASTEXITCODE
if ($code -eq 0) {
    Write-Host "`nMinden teszt sikeres." -ForegroundColor Green
} else {
    Write-Host "`nSikertelen teszt(ek), kilépési kód: $code" -ForegroundColor Red
}
exit $code
