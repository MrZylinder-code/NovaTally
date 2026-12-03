# Testet den Web-Installer. Er laedt NovaTally-Setup.exe samt .sha256, prueft die Pruefsumme und fuehrt den
# Installer still aus.
#   A) Test-Build (laedt von einem lokalen Server statt von GitHub) mit dem frisch gebauten NovaTally-Setup.exe:
#      installiert den Programmordner von 2.0, gleicher Ordner/Aufgaben, Deinstaller vorhanden, startet, deinstalliert.
#      Gegenprobe: falsche Pruefsumme -> bricht ab, nichts installiert.
#   B) dist\NovaTally-WebSetup.exe wie veroeffentlicht gegen das neueste Release auf GitHub.
# Aufruf:  pwsh tools/websetup_test.ps1   (erwartet dist\NovaTally-Setup.exe und dist\NovaTally-WebSetup.exe)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$tmp = [System.IO.Path]::GetTempPath()
$uninstKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{38FBF82F-2686-499D-BAED-00986B4A6DB2}_is1"
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$version = & (Join-Path $PSScriptRoot "version.ps1")
$port = 8765
function Check([bool]$cond, [string]$msg) {
  if (-not $cond) { throw "FEHLER: $msg" }
  Write-Host "OK: $msg"
}
function Run-WebSetup([string]$file, [string]$target) {
  $log = "$target-setup.log"
  $p = Start-Process -FilePath $file -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CURRENTUSER",
    "/DIR=`"$target`"", "/MERGETASKS=`"!autostart,!desktopicon`"", "/LOG=`"$log`"", "/SETUPLOG=`"$target-inner.log`"") -PassThru
  if (-not $p.WaitForExit(300000)) { throw "Web-Installer $file ist nach 5 Minuten noch nicht fertig" }
  return $p.ExitCode
}
function Show-Logs([string]$target) {
  foreach ($f in @("$target-setup.log", "$target-inner.log")) {
    if (Test-Path $f) { Write-Host "--- $f"; Get-Content $f | Select-Object -Last 25 }
  }
}
function Uninstall([string]$target) {
  Start-Process -FilePath "$target\unins000.exe" -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -Wait | Out-Null
  for ($i = 0; $i -lt 30 -and (Test-Path "$target\NovaTally.exe"); $i++) { Start-Sleep -Milliseconds 500 }
}

$size = [math]::Round((Get-Item "dist\NovaTally-WebSetup.exe").Length / 1MB, 1)
Check ($size -lt 8) "Web-Installer ist klein ($size MB)"

# ---------------------------------------------------------------- A) lokal, mit dem neuen Installer
& (Join-Path $PSScriptRoot "build_installer.ps1") -WebSetupTestUrl "http://127.0.0.1:$port/"
Set-Location $root
$srv = Join-Path $tmp ("novatally-release-" + [guid]::NewGuid())
New-Item -ItemType Directory -Force -Path $srv | Out-Null
Copy-Item "dist\NovaTally-Setup.exe" $srv
$hash = (Get-FileHash "$srv\NovaTally-Setup.exe" -Algorithm SHA256).Hash.ToLower()
"$hash  NovaTally-Setup.exe" | Out-File -Encoding ascii "$srv\NovaTally-Setup.exe.sha256"
$server = Start-Process -FilePath "python" -ArgumentList "-m", "http.server", "$port", "--bind", "127.0.0.1", "--directory", "`"$srv`"" -PassThru -WindowStyle Hidden
try {
  for ($i = 0; $i -lt 20 -and -not (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
  Check ([bool](Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue)) "lokaler Release-Server auf Port $port"

  $dir = Join-Path $tmp ("NovaTally-WebTest-" + [guid]::NewGuid())
  $rc = Run-WebSetup "dist\NovaTally-WebSetup-Test.exe" $dir
  if ($rc -ne 0) { Show-Logs $dir; throw "Test-Web-Installer endete mit Code $rc" }
  Check ((Test-Path "$dir\NovaTally.exe") -and (Test-Path "$dir\NovaTally.dll") -and -not (Test-Path "$dir\_internal")) "Programmordner von 2.0 installiert (NovaTally.exe + NovaTally.dll)"
  $installed = (Get-FileHash "$dir\NovaTally.exe" -Algorithm SHA256).Hash
  Check ($installed -eq (Get-FileHash "dist\NovaTally\NovaTally.exe" -Algorithm SHA256).Hash) "installiert ist genau die EXE aus dem geladenen Installer"
  Check (Test-Path "$dir\unins000.exe") "Deinstaller vom heruntergeladenen Installer angelegt"
  $entry = Get-ItemProperty $uninstKey
  Check ($entry.DisplayVersion -eq $version) "'Apps & Features': $($entry.DisplayName) $($entry.DisplayVersion)"
  Check (-not (Get-ItemProperty $runKey -Name NovaTally -ErrorAction SilentlyContinue)) "Autostart-Wahl (aus) weitergegeben"
  Check ((Get-ItemProperty "HKCU:\Software\NovaTally").InstallDir -eq $dir) "Installationsordner weitergegeben"
  Check ((Test-Path "$dir-inner.log") -and (Select-String -Path "$dir-inner.log" -Pattern "Installation process succeeded" -Quiet)) "Protokoll des geladenen Installers: erfolgreich"

  & (Join-Path $PSScriptRoot "smoke_test.ps1") -Exe "$dir\NovaTally.exe" -ExpectVersion $version
  Uninstall $dir
  Check (@(Get-ChildItem $dir -Recurse -File -ErrorAction SilentlyContinue).Count -eq 0) "wieder deinstalliert, keine Programmdateien zurueckgeblieben"
  Check (-not (Test-Path $uninstKey)) "Eintrag unter 'Apps & Features' entfernt"

  # Gegenprobe: Pruefsumme passt nicht zur Datei -> Abbruch, nichts installiert
  ("0" * 64) + "  NovaTally-Setup.exe" | Out-File -Encoding ascii "$srv\NovaTally-Setup.exe.sha256"
  $bad = Join-Path $tmp ("NovaTally-WebTest-" + [guid]::NewGuid())
  $rc = Run-WebSetup "dist\NovaTally-WebSetup-Test.exe" $bad
  Check ($rc -ne 0) "falsche Pruefsumme: Web-Installer bricht ab (Code $rc)"
  Check (-not (Test-Path "$bad\NovaTally.exe")) "falsche Pruefsumme: nichts installiert"
  Check (-not (Test-Path $uninstKey)) "falsche Pruefsumme: kein Eintrag unter 'Apps & Features'"
} finally {
  Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue
  Remove-Item -Recurse -Force $srv -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------- B) wie veroeffentlicht, gegen GitHub
$latest = (Invoke-RestMethod -Uri "https://api.github.com/repos/MrZylinder-code/NovaTally/releases/latest" -Headers @{ "User-Agent" = "NovaTally-CI" }).tag_name.TrimStart("v")
$dir = Join-Path $tmp ("NovaTally-WebTest-" + [guid]::NewGuid())
$rc = Run-WebSetup "dist\NovaTally-WebSetup.exe" $dir
if ($rc -ne 0) { Show-Logs $dir; throw "Web-Installer endete mit Code $rc" }
Check (Test-Path "$dir\NovaTally.exe") "neuestes Release ($latest) von GitHub geladen und installiert"
Check (Test-Path $uninstKey) "Eintrag unter 'Apps & Features' vorhanden"
& (Join-Path $PSScriptRoot "smoke_test.ps1") -Exe "$dir\NovaTally.exe" -ExpectVersion $latest
Uninstall $dir
Check (-not (Test-Path "$dir\NovaTally.exe")) "wieder deinstalliert"
Check (-not (Test-Path $uninstKey)) "Eintrag unter 'Apps & Features' entfernt"
Write-Host "Web-Installer-Test bestanden."
