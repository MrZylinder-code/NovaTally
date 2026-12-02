# Prueft nach tools/build_exe.py beide Varianten: portable EXE (dist\NovaTally.exe) und Programmordner
# (dist\NovaTally\NovaTally.exe mit _internal) - Aufbau, Versionsinfos und Groesse.
# Aufruf:  pwsh tools/check_build.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Check([bool]$cond, [string]$msg) {
  if (-not $cond) { throw "FEHLER: $msg" }
  Write-Host "OK: $msg"
}

$code = (python -c "import novatally; print(novatally.__version__)").Trim()
foreach ($exe in @("dist\NovaTally.exe", "dist\NovaTally\NovaTally.exe")) {
  Check (Test-Path $exe) "$exe vorhanden"
  $v = (Get-Item $exe).VersionInfo
  Check ($v.ProductName -eq "NovaTally" -and $v.ProductVersion -eq $code) "$exe - Versionsinfos: $($v.ProductName) $($v.ProductVersion) - $($v.FileDescription)"
}

$internal = "dist\NovaTally\_internal"
Check (Test-Path $internal -PathType Container) "Programmordner hat den Unterordner _internal"
Check (Test-Path "$internal\novatally\web\index.html") "Oberflaeche liegt in _internal\novatally\web"
Check (-not (Test-Path "dist\NovaTally\NovaTally.old.exe")) "keine Update-Reste im Programmordner"

$oneMB = [math]::Round((Get-Item "dist\NovaTally.exe").Length / 1MB, 1)
$dirMB = [math]::Round(((Get-ChildItem "dist\NovaTally" -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
$files = (Get-ChildItem "dist\NovaTally" -Recurse -File).Count
Write-Host "Groesse: portable EXE $oneMB MB, Programmordner $dirMB MB in $files Dateien"
