# Prueft den Programmordner dist\NovaTally\ (tools/publish_app.ps1): NovaTally.exe mit den richtigen
# Versionsinfos, keine Debug-/Doku-Dateien, keine Reste der Python-Version, Dateiliste fuer den Installer.
# Aufruf:  pwsh tools/check_build.ps1 [-Dir dist\NovaTally]
param([string]$Dir = "dist\NovaTally")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Check([bool]$cond, [string]$msg) {
  if (-not $cond) { throw "FEHLER: $msg" }
  Write-Host "OK: $msg"
}

$version = & (Join-Path $PSScriptRoot "version.ps1")
$exe = Join-Path $Dir "NovaTally.exe"
Check (Test-Path $exe) "$exe vorhanden"
$v = (Get-Item $exe).VersionInfo
Check ($v.ProductName -eq "NovaTally" -and $v.ProductVersion -eq $version) "Produkt: $($v.ProductName) $($v.ProductVersion)"
Check ($v.FileVersion -like "$version*") "Dateiversion $($v.FileVersion)"
Check ($v.CompanyName -eq "MrZylinder-code") "Firma: $($v.CompanyName)"
Check ($v.FileDescription -eq "NovaTally - Spielzeit-Tracker") "Beschreibung: $($v.FileDescription)"
Check ($v.LegalCopyright -like "*MrZylinder-code*") "Copyright: $($v.LegalCopyright)"
Check (Test-Path (Join-Path $Dir "NovaTally.dll")) "NovaTally.dll vorhanden (Programmordner, kein Single-File)"
Check (Test-Path (Join-Path $Dir "coreclr.dll")) "self-contained: .NET-Laufzeit liegt bei"
Add-Type -AssemblyName System.Drawing
$icon = [System.Drawing.Icon]::ExtractAssociatedIcon((Resolve-Path $exe).Path)
Check ($null -ne $icon) "EXE hat ein Symbol"

$junk = @(Get-ChildItem $Dir -Recurse -File -Include *.pdb, *.xml)
Check ($junk.Count -eq 0) "keine .pdb/.xml im Programmordner $(if ($junk) { '(' + ($junk.Name -join ', ') + ')' })"
Check (-not (Test-Path (Join-Path $Dir "_internal"))) "kein _internal (Python-Programmordner)"
Check (-not (Test-Path (Join-Path $Dir "NovaTally.old.exe"))) "keine Update-Reste im Programmordner"

$listFile = Join-Path $Dir "Programmdateien.txt"
Check (Test-Path $listFile) "Dateiliste fuer den Installer vorhanden"
$listed = @(Get-Content $listFile | Where-Object { $_ -and -not $_.StartsWith("#") })
$full = (Resolve-Path $Dir).Path.TrimEnd('\') + '\'
$actual = @(Get-ChildItem $Dir -Recurse -File | ForEach-Object { $_.FullName.Substring($full.Length) })
Check (-not (Compare-Object ($listed | Sort-Object) ($actual | Sort-Object))) "Dateiliste stimmt mit dem Ordner ueberein ($($listed.Count) Dateien)"

$mb = [math]::Round(((Get-ChildItem $Dir -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
Write-Host "Groesse: Programmordner $mb MB in $($actual.Count) Dateien"
