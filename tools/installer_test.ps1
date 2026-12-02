# Testet dist\NovaTally-Setup.exe (installiert den Programmordner NovaTally.exe + _internal):
#   1) frisch installieren, starten
#   2) erneut installieren (Update-Fall) - alte Reste in _internal und vom Update-Button verschwinden
#   3) Update so, wie NovaTally es selbst startet (still, ohne Ordnerangabe) - NovaTally startet danach wieder,
#      der Autostart bleibt so, wie er in NovaTally eingestellt ist (nicht wie bei der ersten Installation)
#   4) deinstallieren - Spieldaten bleiben
#   5) Update ueber eine installierte Einzel-EXE-Version (v1.7.0 aus den GitHub-Releases), die dabei noch laeuft
# Aufruf:  pwsh tools/installer_test.ps1 [-OldVersion v1.7.0]
param([string]$OldVersion = "v1.7.0")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$setup = "dist\NovaTally-Setup.exe"
$tmp = [System.IO.Path]::GetTempPath()
$dir = Join-Path $tmp ("NovaTally-Test-" + [guid]::NewGuid())
$appId = "{38FBF82F-2686-499D-BAED-00986B4A6DB2}_is1"
$uninstKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appId"
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$dataMarker = Join-Path $env:APPDATA "NovaTally\installer-test.txt"
$headers = @{ "X-NovaTally" = "1" }
$base = "http://127.0.0.1:47815"
$version = (python -c "import novatally; print(novatally.__version__)").Trim()

function Run-Setup([string]$file, [string[]]$setupArgs) {
  $log = Join-Path $tmp ("NovaTally-Setup-" + [guid]::NewGuid() + ".log")
  # Nicht -Wait: Das wartet auch auf Kindprozesse - und nach einem Update startet der Installer NovaTally
  $p = Start-Process -FilePath $file -ArgumentList ($setupArgs + "/LOG=`"$log`"") -PassThru
  if (-not $p.WaitForExit(300000)) { throw "Setup $file ist nach 5 Minuten noch nicht fertig" }
  if ($p.ExitCode -ne 0) {
    if (Test-Path $log) { Get-Content $log | Select-Object -Last 30 }
    throw "Setup $file endete mit Code $($p.ExitCode)"
  }
}
function Install([string]$file, [string]$target, [string[]]$extra) {
  Run-Setup $file (@("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CURRENTUSER", "/DIR=`"$target`"") + $extra)
}
function Uninstall([string]$target) {
  Start-Process -FilePath "$target\unins000.exe" -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -Wait | Out-Null
  # Der Deinstaller kopiert sich in einen Temp-Ordner und loescht danach - kurz warten
  for ($i = 0; $i -lt 30 -and (Test-Path "$target\NovaTally.exe"); $i++) { Start-Sleep -Milliseconds 500 }
}
function Check([bool]$cond, [string]$msg) {
  if (-not $cond) { throw "FEHLER: $msg" }
  Write-Host "OK: $msg"
}
function Wait-Ping([int]$seconds = 30) {
  for ($i = 0; $i -lt $seconds; $i++) {
    try { return Invoke-RestMethod -Uri "$base/api/ping" -Headers $headers -TimeoutSec 2 } catch { Start-Sleep -Seconds 1 }
  }
  return $null
}
function Stop-All {
  Get-Process NovaTally -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  for ($i = 0; $i -lt 20; $i++) {
    if (-not (Get-NetTCPConnection -LocalPort 47815 -State Listen -ErrorAction SilentlyContinue)) { return }
    Start-Sleep -Milliseconds 500
  }
}
function Update-Args {
  # Genau der Aufruf, den NovaTally beim Update verwendet - mit dem Autostart-Zustand aus der Registry
  return (python -c "from novatally import autostart, updater; print(updater.setup_args(True, autostart.is_enabled()))").Trim()
}
function Is-Onedir([string]$target) {
  return (Test-Path "$target\NovaTally.exe") -and (Test-Path "$target\_internal" -PathType Container)
}

try {
  # 1) Installation ohne Autostart/Desktop
  Install $setup $dir @("/MERGETASKS=`"!autostart,!desktopicon`"")
  Check (Is-Onedir $dir) "Programmordner installiert nach $dir (NovaTally.exe + _internal)"
  Check (Test-Path "$dir\_internal\novatally\web\index.html") "Oberflaeche liegt in _internal"
  Check ((Get-Item "$dir\NovaTally.exe").VersionInfo.ProductVersion -eq $version) "installierte EXE hat Version $version"
  Check (Test-Path $uninstKey) "Eintrag unter 'Apps & Features' vorhanden"
  $entry = Get-ItemProperty $uninstKey
  Check ($entry.DisplayName -eq "NovaTally") "Anzeigename '$($entry.DisplayName)', Version $($entry.DisplayVersion)"
  $startMenu = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\NovaTally.lnk"
  Check (Test-Path $startMenu) "Startmenue-Verknuepfung vorhanden"
  Check (-not (Get-ItemProperty $runKey -Name NovaTally -ErrorAction SilentlyContinue)) "kein Autostart, weil abgewaehlt"
  Check ((Get-ItemProperty "HKCU:\Software\NovaTally").InstallerAutostart -eq 0) "Autostart-Wahl fuer NovaTally gespeichert (aus)"

  & (Join-Path $PSScriptRoot "smoke_test.ps1") -Exe "$dir\NovaTally.exe"

  # 2) Erneut installieren (wie ein Update), diesmal mit Autostart - mit Resten einer aelteren Version
  Set-Content -Path "$dir\_internal\rest-einer-alten-version.dll" -Value "alt"
  Set-Content -Path "$dir\NovaTally.old.exe" -Value "alt"
  Set-Content -Path "$dir\NovaTally.new.exe" -Value "halb geladen"
  Install $setup $dir @("/MERGETASKS=`"autostart`"")
  $run = (Get-ItemProperty $runKey -Name NovaTally).NovaTally
  Check ($run -eq "`"$dir\NovaTally.exe`" --autostart") "Autostart eingetragen: $run"
  Check (-not (Test-Path "$dir\_internal\rest-einer-alten-version.dll")) "_internal vollstaendig ersetzt (alte Datei entfernt)"
  Check (-not (Test-Path "$dir\NovaTally.old.exe") -and -not (Test-Path "$dir\NovaTally.new.exe")) "Reste des Update-Buttons entfernt"
  Check (Is-Onedir $dir) "Programmordner nach dem Update vollstaendig"

  # 3) Update wie aus NovaTally heraus: ohne /DIR, still, NovaTally startet danach selbst wieder.
  #    Vorher wurde der Autostart in NovaTally ausgeschaltet (installiert war er mit Autostart).
  $env:NOVATALLY_DATA = Join-Path $tmp ("novatally-update-" + [guid]::NewGuid())
  Remove-ItemProperty -Path $runKey -Name NovaTally
  $updateArgs = Update-Args
  Write-Host "Update-Aufruf wie in NovaTally: $updateArgs"
  Run-Setup $setup ($updateArgs -split " ")
  $ping = Wait-Ping 40
  Check ($ping -and $ping.version -eq $version) "NovaTally nach dem stillen Update wieder gestartet (Version $($ping.version))"
  Check (-not (Test-Path "$env:LOCALAPPDATA\Programs\NovaTally\NovaTally.exe")) "in den bisherigen Ordner installiert, nicht in den Standardordner"
  Check (Is-Onedir $dir) "Programmordner nach dem stillen Update vollstaendig"
  Check (-not (Get-ItemProperty $runKey -Name NovaTally -ErrorAction SilentlyContinue)) "in NovaTally ausgeschalteter Autostart bleibt nach dem Update aus"
  Check ((Get-ItemProperty "HKCU:\Software\NovaTally").InstallerAutostart -eq 0) "Autostart-Wahl fuer NovaTally angeglichen (aus)"
  & "$dir\NovaTally.exe" --quit | Out-Null
  Stop-All

  #    Und umgekehrt: in NovaTally wieder eingeschaltet -> bleibt nach dem Update an
  python -c "from novatally import autostart; autostart.set_enabled(True)"
  $updateArgs = Update-Args
  Write-Host "Update-Aufruf wie in NovaTally: $updateArgs"
  Run-Setup $setup ($updateArgs -split " ")
  $ping = Wait-Ping 40
  Check ($ping -and $ping.version -eq $version) "NovaTally nach dem zweiten stillen Update wieder gestartet"
  $run = (Get-ItemProperty $runKey -Name NovaTally -ErrorAction SilentlyContinue).NovaTally
  Check ($run -eq "`"$dir\NovaTally.exe`" --autostart") "in NovaTally eingeschalteter Autostart bleibt an: $run"
  Check ((Get-ItemProperty "HKCU:\Software\NovaTally").InstallerAutostart -eq 1) "Autostart-Wahl fuer NovaTally angeglichen (an)"
  & "$dir\NovaTally.exe" --quit | Out-Null
  Stop-All
  Remove-Item -Recurse -Force $env:NOVATALLY_DATA -ErrorAction SilentlyContinue
  Remove-Item Env:\NOVATALLY_DATA

  # 4) Deinstallieren - Spieldaten muessen bleiben (Standard-Antwort 'Nein')
  New-Item -ItemType Directory -Force -Path (Split-Path $dataMarker) | Out-Null
  Set-Content -Path $dataMarker -Value "darf nicht geloescht werden"
  Uninstall $dir
  Check (-not (Test-Path "$dir\NovaTally.exe")) "NovaTally.exe deinstalliert"
  Check (-not (Test-Path "$dir\_internal")) "_internal deinstalliert"
  Check (-not (Test-Path $uninstKey)) "Eintrag unter 'Apps & Features' entfernt"
  Check (-not (Get-ItemProperty $runKey -Name NovaTally -ErrorAction SilentlyContinue)) "Autostart entfernt"
  Check (-not (Test-Path $startMenu)) "Startmenue-Verknuepfung entfernt"
  Check (Test-Path $dataMarker) "Spieldaten in %APPDATA%\NovaTally sind erhalten geblieben"

  # 5) Update ueber eine Einzel-EXE-Installation ($OldVersion), die gerade laeuft
  $old = Join-Path $tmp ("NovaTally-Alt-" + [guid]::NewGuid())
  New-Item -ItemType Directory -Force -Path $old | Out-Null
  $rel = "https://github.com/MrZylinder-code/NovaTally/releases/download/$OldVersion"
  $oldSetup = Join-Path $old "NovaTally-Setup.exe"
  Invoke-WebRequest -Uri "$rel/NovaTally-Setup.exe" -OutFile $oldSetup -UseBasicParsing
  $sha = (Invoke-RestMethod -Uri "$rel/NovaTally-Setup.exe.sha256").ToString().Trim().Substring(0, 64).ToLower()
  Check ((Get-FileHash $oldSetup -Algorithm SHA256).Hash.ToLower() -eq $sha) "Installer $OldVersion geladen, Pruefsumme stimmt"
  $dir2 = Join-Path $tmp ("NovaTally-Test-" + [guid]::NewGuid())
  Install $oldSetup $dir2 @("/MERGETASKS=`"!autostart,!desktopicon`"")
  Check ((Test-Path "$dir2\NovaTally.exe") -and -not (Test-Path "$dir2\_internal")) "$OldVersion als Einzel-EXE installiert"

  $env:NOVATALLY_DATA = Join-Path $tmp ("novatally-daten-" + [guid]::NewGuid())
  Start-Process -FilePath "$dir2\NovaTally.exe" -ArgumentList "--headless" | Out-Null
  $ping = Wait-Ping 40
  Check ($ping -and $ping.version -eq $OldVersion.TrimStart("v")) "$OldVersion laeuft (Version $($ping.version))"
  Start-Sleep -Seconds 2
  Check (Test-Path "$env:NOVATALLY_DATA\novatally.db") "$OldVersion hat seine Datenbank angelegt"
  $dbBefore = (Get-Item "$env:NOVATALLY_DATA\novatally.db").Length
  Set-Content -Path "$dir2\NovaTally.old.exe" -Value "Rest vom Update-Button"

  Install $setup $dir2 @()   # laeuft noch - der Installer muss es beenden
  Check (Is-Onedir $dir2) "Update auf den Programmordner (NovaTally.exe + _internal)"
  Check ((Get-Item "$dir2\NovaTally.exe").VersionInfo.ProductVersion -eq $version) "EXE nach dem Update hat Version $version"
  Check (-not (Test-Path "$dir2\NovaTally.old.exe")) "NovaTally.old.exe entfernt"
  Check (-not (Get-NetTCPConnection -LocalPort 47815 -State Listen -ErrorAction SilentlyContinue)) "alte Version vom Installer beendet"
  Check (Test-Path "$env:NOVATALLY_DATA\novatally.db") "Datenbank noch da ($dbBefore Bytes vor dem Update)"

  Start-Process -FilePath "$dir2\NovaTally.exe" -ArgumentList "--headless" | Out-Null
  $ping = Wait-Ping 40
  Check ($ping -and $ping.version -eq $version) "neue Version laeuft mit den alten Daten (Version $($ping.version))"
  $o = Invoke-RestMethod -Uri "$base/api/overview?range=30" -Headers $headers
  Check ($null -ne $o) "Uebersicht aus der uebernommenen Datenbank abrufbar"
  & "$dir2\NovaTally.exe" --quit | Out-Null
  Stop-All

  Uninstall $dir2
  Check (-not (Test-Path "$dir2\NovaTally.exe") -and -not (Test-Path "$dir2\_internal")) "nach dem Update sauber deinstalliert"
  Check (-not (Test-Path $uninstKey)) "Eintrag unter 'Apps & Features' entfernt"
  Check (Test-Path "$env:NOVATALLY_DATA\novatally.db") "Datenbank auch nach dem Deinstallieren erhalten"
  Write-Host "Installer-Test bestanden."
} finally {
  Stop-All
  if ($env:NOVATALLY_DATA) {
    Remove-Item -Recurse -Force $env:NOVATALLY_DATA -ErrorAction SilentlyContinue
    Remove-Item Env:\NOVATALLY_DATA -ErrorAction SilentlyContinue
  }
  Remove-Item -Force $dataMarker -ErrorAction SilentlyContinue
}
