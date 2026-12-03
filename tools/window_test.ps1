# Startet die gebaute EXE MIT Fenster (Demo-Modus) und prueft:
#  - NovaTally hat ein eigenes Fenster mit dem Titel "NovaTally" (kein Edge-Fenster)
#  - ein zweiter Start oeffnet kein weiteres Fenster, sondern zeigt das vorhandene
#  - mit -CheckLoaded (C#-App): das Fenster hat die Oberflaeche wirklich geladen (Zeile im Log)
# Aufruf:  pwsh tools/window_test.ps1 [-Exe dist\NovaTally.exe] [-CheckLoaded]
param([string]$Exe = "dist\NovaTally.exe", [switch]$CheckLoaded)
$ErrorActionPreference = "Stop"

$env:NOVATALLY_DATA = Join-Path ([System.IO.Path]::GetTempPath()) ("novatally-fenster-" + [guid]::NewGuid())
$headers = @{ "X-NovaTally" = "1" }
$base = "http://127.0.0.1:47815"
$edgeBefore = @(Get-Process msedge -ErrorAction SilentlyContinue).Count
$p = Start-Process -FilePath $Exe -ArgumentList "--demo" -PassThru
try {
  $title = $null
  for ($i = 0; $i -lt 40 -and -not $title; $i++) {
    Start-Sleep -Seconds 1
    if (-not (Get-Process -Id $p.Id -ErrorAction SilentlyContinue)) { throw "NovaTally hat sich beendet - siehe Log" }
    # Das Fenster gehoert dem Programm-Prozess (Kind des Starters), daher alle NovaTally-Prozesse ansehen
    $win = Get-Process NovaTally -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle } | Select-Object -First 1
    if ($win) { $title = $win.MainWindowTitle; $winPid = $win.Id }
  }
  if ($title -ne "NovaTally") { throw "Kein eigenes Fenster gefunden (Fenstertitel: '$title')" }
  Write-Host "OK: eigenes Fenster '$title' gehoert zu NovaTally.exe (PID $winPid)"
  if ($CheckLoaded) {
    $logFile = Join-Path $env:NOVATALLY_DATA "demo\novatally.log"
    $loaded = $null
    for ($i = 0; $i -lt 30 -and -not $loaded; $i++) {
      if (Test-Path $logFile) { $loaded = Select-String -Path $logFile -Pattern "Oberfl.che geladen|Oberfl.che nicht geladen" | Select-Object -First 1 }
      if (-not $loaded) { Start-Sleep -Seconds 1 }
    }
    if (-not $loaded -or $loaded.Line -match "nicht geladen") { throw "Fenster hat die Oberflaeche nicht geladen: $($loaded.Line)" }
    Write-Host "OK: $($loaded.Line -replace '^.*novatally: ', '')"
  }

  $r = Invoke-RestMethod -Method Post -Uri "$base/api/window/show" -Headers $headers -Body "{}" -ContentType "application/json"
  if (-not $r.ok) { throw "Fenster zeigen per API fehlgeschlagen" }

  # zweiter Start: darf kein zweites Fenster/keinen zweiten Prozess hinterlassen
  $second = Start-Process -FilePath $Exe -ArgumentList "--demo" -PassThru
  if (-not $second.WaitForExit(20000)) { throw "Zweiter Start hat sich nicht beendet" }
  Start-Sleep -Seconds 2
  $count = @(Get-Process NovaTally -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -eq "NovaTally" }).Count
  $edgeAfter = @(Get-Process msedge -ErrorAction SilentlyContinue).Count
  Write-Host "OK: zweiter Start beendet; NovaTally-Fenster: $count; Edge-Prozesse vorher/nachher: $edgeBefore/$edgeAfter"
  if ($count -ne 1) { throw "Erwartet genau ein NovaTally-Fenster, gefunden: $count" }
} finally {
  Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
  # Eine PyInstaller-EXE laeuft als zwei Prozesse (Starter + Programm) - beide beenden
  Get-Process NovaTally -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  for ($i = 0; $i -lt 20; $i++) {
    if (-not (Get-NetTCPConnection -LocalPort 47815 -State Listen -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 500
  }
  $log = Join-Path $env:NOVATALLY_DATA "demo\novatally.log"
  if (Test-Path $log) { Write-Host "--- Log:"; Get-Content $log | Select-Object -Last 15 }
  Remove-Item -Recurse -Force $env:NOVATALLY_DATA -ErrorAction SilentlyContinue
}
