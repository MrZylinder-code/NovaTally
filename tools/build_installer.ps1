# Baut dist\NovaTally-Setup.exe und dist\NovaTally-WebSetup.exe mit Inno Setup (erwartet den Programmordner
# dist\NovaTally\ aus tools\publish_app.ps1).
# Fehlt Inno Setup, wird es per winget oder Chocolatey installiert (falls vorhanden).
# Aufruf:  pwsh tools/build_installer.ps1
#          pwsh tools/build_installer.ps1 -WebSetupTestUrl http://127.0.0.1:8765/
#            -> nur dist\NovaTally-WebSetup-Test.exe: Web-Installer, der von dieser Adresse statt von GitHub laedt
#               (fuer tools\websetup_test.ps1; wird nicht veroeffentlicht)
param([string]$WebSetupTestUrl = "")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Find-Iscc {
  $candidates = @(
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
  )
  foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
  $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
  if ($cmd) { return $cmd.Source }
  return $null
}

$iscc = Find-Iscc
if (-not $iscc) {
  Write-Host "Inno Setup nicht gefunden - wird installiert ..."
  if (Get-Command choco -ErrorAction SilentlyContinue) {
    choco install innosetup -y --no-progress | Out-Null
  } elseif (Get-Command winget -ErrorAction SilentlyContinue) {
    winget install --id JRSoftware.InnoSetup -e --silent --accept-package-agreements --accept-source-agreements | Out-Null
  }
  $iscc = Find-Iscc
}
if (-not $iscc) { throw "Inno Setup (ISCC.exe) nicht gefunden. Bitte von https://jrsoftware.org/isdl.php installieren." }
# Der Installer enthaelt den Programmordner von NovaTally 2.0 (tools\publish_app.ps1)
foreach ($f in @("NovaTally.exe", "NovaTally.dll", "Programmdateien.txt")) {
  if (-not (Test-Path "dist\NovaTally\$f")) { throw "dist\NovaTally\$f fehlt - zuerst tools\publish_app.ps1 ausfuehren." }
}
if (Test-Path "dist\NovaTally\_internal") { throw "dist\NovaTally\ enthaelt _internal (Python-Build) - tools\publish_app.ps1 neu ausfuehren." }

$version = & (Join-Path $PSScriptRoot "version.ps1")
if ($WebSetupTestUrl) {
  & $iscc "/Qp" "/DMyAppVersion=$version" "/DWebSetup" "/DLatestUrl=$WebSetupTestUrl" "/DOutputName=NovaTally-WebSetup-Test" "installer\NovaTally.iss"
  if ($LASTEXITCODE -ne 0) { throw "Inno Setup (Test-Web-Installer) ist mit Fehler $LASTEXITCODE abgebrochen." }
  if (-not (Test-Path "dist\NovaTally-WebSetup-Test.exe")) { throw "dist\NovaTally-WebSetup-Test.exe wurde nicht erzeugt." }
  Write-Host "Fertig: $root\dist\NovaTally-WebSetup-Test.exe (laedt von $WebSetupTestUrl)"
  exit 0
}
Write-Host "Baue Installer fuer Version $version mit $iscc"
& $iscc "/Qp" "/DMyAppVersion=$version" "installer\NovaTally.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup ist mit Fehler $LASTEXITCODE abgebrochen." }
& $iscc "/Qp" "/DMyAppVersion=$version" "/DWebSetup" "installer\NovaTally.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup (Web-Installer) ist mit Fehler $LASTEXITCODE abgebrochen." }
foreach ($f in @("NovaTally-Setup.exe", "NovaTally-WebSetup.exe")) {
  if (-not (Test-Path "dist\$f")) { throw "dist\$f wurde nicht erzeugt." }
  Write-Host "Fertig: $root\dist\$f ($([math]::Round((Get-Item dist\$f).Length / 1MB, 1)) MB)"
}
