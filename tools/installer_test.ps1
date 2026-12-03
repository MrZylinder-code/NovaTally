# Testet dist\NovaTally-Setup.exe (installiert den Programmordner von NovaTally 2.0: NovaTally.exe + .NET-Dateien):
#   1) frisch installieren, starten
#   2) erneut installieren (Update-Fall) - Reste von 1.x (_internal, Update-Button) und Dateien einer frueheren
#      2.x-Version (laut Programmdateien.txt) verschwinden, fremde Dateien im Ordner bleiben
#   3) Update so, wie NovaTally es selbst startet (still, ohne Ordnerangabe) - NovaTally startet danach wieder,
#      der Autostart bleibt so, wie er in NovaTally eingestellt ist (beide Richtungen)
#   4) deinstallieren - Spieldaten bleiben, der WebView2-Zwischenspeicher verschwindet
#   5) Update ueber eine laufende Einzel-EXE-Installation ($OldVersion aus den GitHub-Releases, Pruefsumme geprueft)
#   6) Update ueber einen laufenden Python-Programmordner 1.8.0 (-Py18Setup, in der CI aus dec7a26 gebaut), so wie
#      1.8.0 den Installer startet
#   5) und 6): danach laeuft die C#-Version mit derselben Datenbank und denselben Sitzungen, der Autostart zeigt auf
#   {app}\NovaTally.exe, keine Python-Reste.
# Aufruf:  pwsh tools/installer_test.ps1 [-OldVersion v1.7.0] [-Py18Setup <NovaTally-Setup.exe von 1.8.0>]
param([string]$OldVersion = "v1.7.0", [string]$Py18Setup = "")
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
$webviewDir = Join-Path $env:APPDATA "NovaTally\webview"
$headers = @{ "X-NovaTally" = "1" }
$base = "http://127.0.0.1:47815"
$version = & (Join-Path $PSScriptRoot "version.ps1")
if ($Py18Setup) { $Py18Setup = (Resolve-Path $Py18Setup).Path }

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
function Update-Args([bool]$autostartOn) {
  # Genau der Aufruf, den NovaTally beim Update verwendet (Updater.SetupArgs in C#, updater.setup_args in 1.8.0 -
  # beide Tests pruefen diesen Text) - mit dem Autostart-Zustand, wie er gerade in NovaTally eingestellt ist
  $tasks = if ($autostartOn) { "autostart" } else { "!autostart" }
  return @("/SILENT", "/NORESTART", "/STARTAPP=1", "/MERGETASKS=`"$tasks`"")
}
function Autostart-On { return [bool](Get-ItemProperty $runKey -Name NovaTally -ErrorAction SilentlyContinue) }
function Is-Dotnet([string]$target) {
  return (Test-Path "$target\NovaTally.exe") -and (Test-Path "$target\NovaTally.dll") -and (Test-Path "$target\Programmdateien.txt") -and
    -not (Test-Path "$target\_internal")
}
function Post([string]$path, $body) {
  return Invoke-RestMethod -Method Post -Uri "$base$path" -Headers $headers -ContentType "application/json; charset=utf-8" `
    -Body ([System.Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Compress)))
}
function Add-TestSessions {
  # Ein Spiel und drei Sitzungen ueber die API der laufenden (alten) Version anlegen
  $g = Post "/api/games/add" @{ exe = "C:\Spiele\Uebergangsspiel\Uebergang.exe"; name = "Uebergangsspiel" }
  $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
  foreach ($d in 3, 2, 1) {
    $start = $now - $d * 86400
    Post "/api/session/add" @{ game_id = $g.id; start = $start; end = $start + 1800 + $d * 60 } | Out-Null
  }
}
function Sessions-Text {
  # Sitzungen als vergleichbarer Text: id, Start, Ende, Spiel
  $list = Invoke-RestMethod -Uri "$base/api/sessions?limit=5000" -Headers $headers
  $lines = foreach ($s in $list) { "$($s.id)|$($s.start)|$($s.end)|$($s.open)|$($s.game.name)" }
  return ($lines -join "`n")
}
function Check-AfterUpgrade([string]$target, [string]$sessionsBefore, [string]$from) {
  $ping = Wait-Ping 40
  Check ($ping -and $ping.version -eq $version) "nach dem Update von $from laeuft die C#-Version (Version $($ping.version))"
  $exe = Long-Path "$target\NovaTally.exe"
  $p = @(Get-Process NovaTally -ErrorAction SilentlyContinue | Where-Object { $_.Path })
  Check ($p.Count -eq 1 -and $p[0].Path -eq $exe) "genau ein Prozess, aus dem Programmordner: $($p.Path -join ', ')"
  $after = Sessions-Text
  Check ($after -eq $sessionsBefore) "dieselbe Datenbank mit denselben Sitzungen ($(($after -split "`n").Count) Sitzungen)"
  Check (Is-Dotnet $target) "Programmordner von 2.0 (NovaTally.exe, NovaTally.dll), kein _internal"
  Check (-not (Test-Path "$target\NovaTally.old.exe") -and -not (Test-Path "$target\NovaTally.new.exe")) "keine Reste des Update-Buttons"
  Check ((Get-Item "$target\NovaTally.exe").VersionInfo.ProductVersion -eq $version) "EXE hat Version $version"
  $run = (Get-ItemProperty $runKey -Name NovaTally -ErrorAction SilentlyContinue).NovaTally
  Check ($run -eq "`"$target\NovaTally.exe`" --autostart") "Autostart zeigt auf die neue EXE: $run"
  Check ((Get-ItemProperty "HKCU:\Software\NovaTally").InstallDir -eq $target) "Installationsordner unveraendert"
  Check ((Get-ItemProperty $uninstKey).DisplayVersion -eq $version) "'Apps & Features' zeigt Version $version"
}
Add-Type -Namespace NovaTallyTest -Name Native -MemberDefinition @"
[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
public static extern uint GetLongPathName(string shortPath, System.Text.StringBuilder longPath, uint size);
"@
function Long-Path([string]$path) {
  # %TEMP% ist auf dem Runner eine 8.3-Kurzform (RUNNER~1); Windows meldet Prozesspfade lang
  $sb = New-Object System.Text.StringBuilder 1024
  if ([NovaTallyTest.Native]::GetLongPathName($path, $sb, 1024) -gt 0) { return $sb.ToString() }
  return $path
}
function New-Data {
  $env:NOVATALLY_DATA = Join-Path $tmp ("novatally-daten-" + [guid]::NewGuid())
}

try {
  # 1) Installation ohne Autostart/Desktop
  Install $setup $dir @("/MERGETASKS=`"!autostart,!desktopicon`"")
  Check (Is-Dotnet $dir) "Programmordner installiert nach $dir (NovaTally.exe, NovaTally.dll, Programmdateien.txt)"
  Check ((Get-Item "$dir\NovaTally.exe").VersionInfo.ProductVersion -eq $version) "installierte EXE hat Version $version"
  $count = @(Get-ChildItem $dir -Recurse -File).Count
  $mb = [math]::Round(((Get-ChildItem $dir -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
  Write-Host "Installiert: $count Dateien, $mb MB"
  Check (Test-Path $uninstKey) "Eintrag unter 'Apps & Features' vorhanden"
  $entry = Get-ItemProperty $uninstKey
  Check ($entry.DisplayName -eq "NovaTally" -and $entry.DisplayVersion -eq $version) "Anzeigename '$($entry.DisplayName)', Version $($entry.DisplayVersion)"
  $startMenu = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\NovaTally.lnk"
  Check (Test-Path $startMenu) "Startmenue-Verknuepfung vorhanden"
  Check (-not (Autostart-On)) "kein Autostart, weil abgewaehlt"
  Check ((Get-ItemProperty "HKCU:\Software\NovaTally").InstallerAutostart -eq 0) "Autostart-Wahl fuer NovaTally gespeichert (aus)"
  Check ((Get-ItemProperty "HKCU:\Software\NovaTally").InstallDir -eq $dir) "Installationsordner fuer NovaTally gespeichert"

  & (Join-Path $PSScriptRoot "smoke_test.ps1") -Exe "$dir\NovaTally.exe" -ExpectVersion $version

  # 2) Erneut installieren (wie ein Update), diesmal mit Autostart - mit Resten aelterer Versionen
  New-Item -ItemType Directory -Force -Path "$dir\_internal", "$dir\runtimes\alt" | Out-Null
  Set-Content -Path "$dir\_internal\rest-einer-python-version.dll" -Value "alt"
  Set-Content -Path "$dir\NovaTally.old.exe" -Value "alt"
  Set-Content -Path "$dir\NovaTally.new.exe" -Value "halb geladen"
  Set-Content -Path "$dir\Veraltet.dll" -Value "gibt es in der neuen Version nicht mehr"
  Set-Content -Path "$dir\runtimes\alt\Veraltet.dll" -Value "gibt es in der neuen Version nicht mehr"
  Add-Content -Path "$dir\Programmdateien.txt" -Value "Veraltet.dll", "runtimes\alt\Veraltet.dll", "..\ausserhalb.txt", "C:\Windows\win.ini"
  Set-Content -Path "$dir\fremd.txt" -Value "gehoert nicht zu NovaTally"
  Install $setup $dir @("/MERGETASKS=`"autostart`"")
  $run = (Get-ItemProperty $runKey -Name NovaTally).NovaTally
  Check ($run -eq "`"$dir\NovaTally.exe`" --autostart") "Autostart eingetragen: $run"
  Check (-not (Test-Path "$dir\_internal")) "_internal (Python) entfernt"
  Check (-not (Test-Path "$dir\NovaTally.old.exe") -and -not (Test-Path "$dir\NovaTally.new.exe")) "Reste des Update-Buttons entfernt"
  Check (-not (Test-Path "$dir\Veraltet.dll") -and -not (Test-Path "$dir\runtimes\alt")) "Dateien der frueheren Version entfernt (laut Programmdateien.txt), leerer Unterordner auch"
  Check (Test-Path "$dir\fremd.txt") "fremde Datei im Ordner bleibt unberuehrt"
  Check (Test-Path "C:\Windows\win.ini") "Eintraege ausserhalb des Ordners werden ignoriert"
  Check (Is-Dotnet $dir) "Programmordner nach dem Update vollstaendig"
  Check (@(Get-ChildItem $dir -Recurse -File).Count -eq $count + 1) "gleich viele Dateien wie bei der ersten Installation (plus fremd.txt)"
  Remove-Item "$dir\fremd.txt"

  # 3) Update wie aus NovaTally heraus: ohne /DIR, still, NovaTally startet danach selbst wieder.
  #    Vorher wurde der Autostart in NovaTally ausgeschaltet (installiert war er mit Autostart).
  New-Data
  Remove-ItemProperty -Path $runKey -Name NovaTally
  $updateArgs = Update-Args (Autostart-On)
  Write-Host "Update-Aufruf wie in NovaTally: $updateArgs"
  Run-Setup $setup $updateArgs
  $ping = Wait-Ping 40
  Check ($ping -and $ping.version -eq $version) "NovaTally nach dem stillen Update wieder gestartet (Version $($ping.version))"
  Check (-not (Test-Path "$env:LOCALAPPDATA\Programs\NovaTally\NovaTally.exe")) "in den bisherigen Ordner installiert, nicht in den Standardordner"
  Check (Is-Dotnet $dir) "Programmordner nach dem stillen Update vollstaendig"
  Check (-not (Autostart-On)) "in NovaTally ausgeschalteter Autostart bleibt nach dem Update aus"
  Check ((Get-ItemProperty "HKCU:\Software\NovaTally").InstallerAutostart -eq 0) "Autostart-Wahl fuer NovaTally angeglichen (aus)"
  & "$dir\NovaTally.exe" --quit | Out-Null
  Stop-All

  #    Und umgekehrt: in NovaTally wieder eingeschaltet (gleicher Wert, den NovaTally schreibt) -> bleibt nach dem Update an
  Set-ItemProperty -Path $runKey -Name NovaTally -Value "`"$dir\NovaTally.exe`" --autostart"
  $updateArgs = Update-Args (Autostart-On)
  Write-Host "Update-Aufruf wie in NovaTally: $updateArgs"
  Run-Setup $setup $updateArgs
  $ping = Wait-Ping 40
  Check ($ping -and $ping.version -eq $version) "NovaTally nach dem zweiten stillen Update wieder gestartet"
  $run = (Get-ItemProperty $runKey -Name NovaTally -ErrorAction SilentlyContinue).NovaTally
  Check ($run -eq "`"$dir\NovaTally.exe`" --autostart") "in NovaTally eingeschalteter Autostart bleibt an: $run"
  Check ((Get-ItemProperty "HKCU:\Software\NovaTally").InstallerAutostart -eq 1) "Autostart-Wahl fuer NovaTally angeglichen (an)"
  & "$dir\NovaTally.exe" --quit | Out-Null
  Stop-All
  Remove-Item -Recurse -Force $env:NOVATALLY_DATA -ErrorAction SilentlyContinue
  Remove-Item Env:\NOVATALLY_DATA

  # 4) Deinstallieren - Spieldaten muessen bleiben (Standard-Antwort 'Nein'), der WebView2-Zwischenspeicher nicht
  New-Item -ItemType Directory -Force -Path (Split-Path $dataMarker), "$webviewDir\EBWebView" | Out-Null
  Set-Content -Path $dataMarker -Value "darf nicht geloescht werden"
  Set-Content -Path "$webviewDir\EBWebView\Local State" -Value "{}"
  Uninstall $dir
  Check (-not (Test-Path "$dir\NovaTally.exe") -and -not (Test-Path "$dir\NovaTally.dll")) "NovaTally.exe und NovaTally.dll deinstalliert"
  Check (@(Get-ChildItem $dir -Recurse -File -ErrorAction SilentlyContinue).Count -eq 0) "keine Programmdateien zurueckgeblieben"
  Check (-not (Test-Path $uninstKey)) "Eintrag unter 'Apps & Features' entfernt"
  Check (-not (Autostart-On)) "Autostart entfernt"
  Check (-not (Test-Path $startMenu)) "Startmenue-Verknuepfung entfernt"
  Check (-not (Test-Path $webviewDir)) "WebView2-Zwischenspeicher (%APPDATA%\NovaTally\webview) entfernt"
  Check (Test-Path $dataMarker) "Spieldaten in %APPDATA%\NovaTally sind erhalten geblieben"

  # 5) Update ueber eine Einzel-EXE-Installation ($OldVersion) mit Autostart, die gerade laeuft - so, wie ein
  #    Nutzer von 1.7.0 den neuen Installer von Hand startet (gleicher Ordner und Aufgaben wie zuletzt gewaehlt)
  $old = Join-Path $tmp ("NovaTally-Alt-" + [guid]::NewGuid())
  New-Item -ItemType Directory -Force -Path $old | Out-Null
  $rel = "https://github.com/MrZylinder-code/NovaTally/releases/download/$OldVersion"
  $oldSetup = Join-Path $old "NovaTally-Setup.exe"
  Invoke-WebRequest -Uri "$rel/NovaTally-Setup.exe" -OutFile $oldSetup -UseBasicParsing
  $sha = (Invoke-RestMethod -Uri "$rel/NovaTally-Setup.exe.sha256").ToString().Trim().Substring(0, 64).ToLower()
  Check ((Get-FileHash $oldSetup -Algorithm SHA256).Hash.ToLower() -eq $sha) "Installer $OldVersion geladen, Pruefsumme stimmt"
  $dir2 = Join-Path $tmp ("NovaTally-Test-" + [guid]::NewGuid())
  Install $oldSetup $dir2 @("/MERGETASKS=`"autostart,!desktopicon`"")
  Check ((Test-Path "$dir2\NovaTally.exe") -and -not (Test-Path "$dir2\_internal") -and -not (Test-Path "$dir2\NovaTally.dll")) "$OldVersion als Einzel-EXE installiert"

  New-Data
  Start-Process -FilePath "$dir2\NovaTally.exe" -ArgumentList "--headless" | Out-Null
  $ping = Wait-Ping 40
  Check ($ping -and $ping.version -eq $OldVersion.TrimStart("v")) "$OldVersion laeuft (Version $($ping.version))"
  Add-TestSessions
  $before = Sessions-Text
  Check (($before -split "`n").Count -ge 3) "$OldVersion hat Testsitzungen gespeichert"
  Set-Content -Path "$dir2\NovaTally.old.exe" -Value "Rest vom Update-Button"

  Install $setup $dir2 @()   # laeuft noch - der Installer muss es beenden
  Check (-not (Get-NetTCPConnection -LocalPort 47815 -State Listen -ErrorAction SilentlyContinue)) "alte Version vom Installer beendet"
  Start-Process -FilePath "$dir2\NovaTally.exe" -ArgumentList "--headless" | Out-Null
  Check-AfterUpgrade $dir2 $before $OldVersion
  & "$dir2\NovaTally.exe" --quit | Out-Null
  Stop-All

  Uninstall $dir2
  Check (-not (Test-Path "$dir2\NovaTally.exe") -and -not (Test-Path "$dir2\NovaTally.dll")) "nach dem Update sauber deinstalliert"
  Check (-not (Test-Path $uninstKey)) "Eintrag unter 'Apps & Features' entfernt"
  Check (Test-Path "$env:NOVATALLY_DATA\novatally.db") "Datenbank auch nach dem Deinstallieren erhalten"
  Remove-Item -Recurse -Force $env:NOVATALLY_DATA -ErrorAction SilentlyContinue

  # 6) Update ueber den Python-Programmordner 1.8.0 (laeuft, Autostart an), so wie 1.8.0 den Installer startet
  if (-not $Py18Setup) {
    Write-Host "Uebersprungen: Update ueber 1.8.0 (Python) - kein -Py18Setup angegeben"
  } else {
    $dir3 = Join-Path $tmp ("NovaTally-Py-" + [guid]::NewGuid())
    Install $Py18Setup $dir3 @("/MERGETASKS=`"autostart,!desktopicon`"")
    Check ((Test-Path "$dir3\NovaTally.exe") -and (Test-Path "$dir3\_internal" -PathType Container)) "1.8.0 als Python-Programmordner installiert (NovaTally.exe + _internal)"
    New-Data
    Start-Process -FilePath "$dir3\NovaTally.exe" -ArgumentList "--headless" | Out-Null
    $ping = Wait-Ping 60
    Check ($ping -and $ping.version -eq "1.8.0") "1.8.0 (Python) laeuft (Version $($ping.version))"
    Add-TestSessions
    $before = Sessions-Text
    Check (($before -split "`n").Count -ge 3) "1.8.0 hat Testsitzungen gespeichert"
    $updateArgs = Update-Args (Autostart-On)
    Write-Host "Update-Aufruf wie in 1.8.0: $updateArgs"
    Run-Setup $setup $updateArgs   # 1.8.0 laeuft noch - der Installer beendet es und startet danach die neue Version
    Check-AfterUpgrade $dir3 $before "1.8.0 (Python)"
    & "$dir3\NovaTally.exe" --quit | Out-Null
    Stop-All
    Uninstall $dir3
    Check (@(Get-ChildItem $dir3 -Recurse -File -ErrorAction SilentlyContinue).Count -eq 0) "nach dem Update von 1.8.0 sauber deinstalliert"
    Check (-not (Test-Path $uninstKey)) "Eintrag unter 'Apps & Features' entfernt"
    Check (Test-Path "$env:NOVATALLY_DATA\novatally.db") "Datenbank auch nach dem Deinstallieren erhalten"
  }
  Write-Host "Installer-Test bestanden."
} finally {
  Stop-All
  if ($env:NOVATALLY_DATA) {
    Remove-Item -Recurse -Force $env:NOVATALLY_DATA -ErrorAction SilentlyContinue
    Remove-Item Env:\NOVATALLY_DATA -ErrorAction SilentlyContinue
  }
  Remove-Item -Force $dataMarker -ErrorAction SilentlyContinue
}
