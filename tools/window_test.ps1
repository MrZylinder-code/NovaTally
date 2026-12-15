# Startet die gebaute EXE MIT Fenster (Demo-Modus) und prueft:
#  - NovaTally hat ein eigenes Fenster mit dem Titel "NovaTally" (kein Edge-Fenster)
#  - ein zweiter Start oeffnet kein weiteres Fenster, sondern zeigt das vorhandene
#  - mit -CheckLoaded (C#-App): das Fenster hat die Oberflaeche wirklich geladen (Zeile im Log); dazu Speicher:
#    nach dem Schliessen gibt NovaTally WebView2 frei (hier nach 5 s statt 5 min), danach laedt das Fenster neu
# Aufruf:  pwsh tools/window_test.ps1 [-Exe dist\NovaTally.exe] [-CheckLoaded]
param([string]$Exe = "dist\NovaTally.exe", [switch]$CheckLoaded)
$ErrorActionPreference = "Stop"

# Speicher von NovaTally samt aller Kindprozesse (WebView2: msedgewebview2.exe)
function Get-TreeMemory([int]$RootId) {
  $all = @(Get-CimInstance Win32_Process)
  $ids = [System.Collections.Generic.HashSet[int]]::new()
  [void]$ids.Add($RootId)
  do {
    $added = $false
    foreach ($q in $all) {
      if ($ids.Contains([int]$q.ParentProcessId) -and $ids.Add([int]$q.ProcessId)) { $added = $true }
    }
  } while ($added)
  $procs = @($all | Where-Object { $ids.Contains([int]$_.ProcessId) })
  [pscustomobject]@{
    Processes = $procs.Count
    WebView   = @($procs | Where-Object Name -eq "msedgewebview2.exe").Count
    WorkingMB = [math]::Round((($procs | Measure-Object WorkingSetSize -Sum).Sum) / 1MB)
    PrivateMB = [math]::Round((($procs | Measure-Object PrivatePageCount -Sum).Sum) / 1MB)
  }
}
function Format-Memory($m) { "$($m.WorkingMB) MB Arbeitssatz, $($m.PrivateMB) MB privat, $($m.Processes) Prozesse ($($m.WebView) WebView2)" }

$env:NOVATALLY_WEBVIEW_RELEASE_SECONDS = "5"
$env:NOVATALLY_DATA = Join-Path ([System.IO.Path]::GetTempPath()) ("novatally-fenster-" + [guid]::NewGuid())
$headers = @{ "X-NovaTally" = "1" }
. (Join-Path $PSScriptRoot "nt_api.ps1")  # NtHeaders: dazu der Zugriffsschluessel der laufenden Instanz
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
    # Die Seite fragt sofort /api/status ab. Ohne das Cookie vom Einstieg (/?t=...) weist der Server das ab und
    # schreibt es ins Log - dann zeigte das Fenster nur "Kein Zugriff".
    Start-Sleep -Seconds 3
    if (Select-String -Path $logFile -Pattern "abgewiesen" -Quiet) { throw "Fenster hat keinen Zugriff auf die Daten (Zugriffsschluessel fehlt)" }
    Write-Host "OK: das Fenster bekommt seine Daten (keine abgewiesene Anfrage im Log)"
  }

  $r = Invoke-RestMethod -Method Post -Uri "$base/api/window/show" -Headers (NtHeaders) -Body "{}" -ContentType "application/json"
  if (-not $r.ok) { throw "Fenster zeigen per API fehlgeschlagen" }

  # zweiter Start: darf kein zweites Fenster/keinen zweiten Prozess hinterlassen
  $second = Start-Process -FilePath $Exe -ArgumentList "--demo" -PassThru
  if (-not $second.WaitForExit(20000)) { throw "Zweiter Start hat sich nicht beendet" }
  Start-Sleep -Seconds 2
  $count = @(Get-Process NovaTally -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -eq "NovaTally" }).Count
  $edgeAfter = @(Get-Process msedge -ErrorAction SilentlyContinue).Count
  Write-Host "OK: zweiter Start beendet; NovaTally-Fenster: $count; Edge-Prozesse vorher/nachher: $edgeBefore/$edgeAfter"
  if ($count -ne 1) { throw "Erwartet genau ein NovaTally-Fenster, gefunden: $count" }

  if ($CheckLoaded) {
    $logFile = Join-Path $env:NOVATALLY_DATA "demo\novatally.log"
    $open = Get-TreeMemory $winPid
    Write-Host "Speicher mit offenem Fenster: $(Format-Memory $open)"
    # Schliessen wie mit dem X (SC_CLOSE) versteckt nur; nach der Wartezeit gibt NovaTally WebView2 frei.
    # Nicht CloseMainWindow(): Ein WM_CLOSE von aussen meldet WinForms als TaskManagerClosing - NovaTally beendet sich.
    Add-Type -Namespace NovaTallyTest -Name Win -MemberDefinition '[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);'
    $hwnd = (Get-Process -Id $winPid).MainWindowHandle
    if (-not [NovaTallyTest.Win]::PostMessage($hwnd, 0x0112, [IntPtr]0xF060, [IntPtr]::Zero)) { throw "Fenster liess sich nicht schliessen" }
    $released = $null
    for ($i = 0; $i -lt 60 -and -not $released; $i++) {
      Start-Sleep -Seconds 1
      if (Select-String -Path $logFile -Pattern "WebView2 freigegeben" -Quiet) {
        $m = Get-TreeMemory $winPid
        if ($m.WebView -eq 0) { $released = $m }
      }
    }
    if (-not $released) { throw "WebView2 wurde nach dem Schliessen nicht freigegeben: $(Format-Memory (Get-TreeMemory $winPid))" }
    Start-Sleep -Seconds 3  # Speicher nach der Freigabe zur Ruhe kommen lassen
    $released = Get-TreeMemory $winPid
    Write-Host "Speicher nach Freigabe:       $(Format-Memory $released)"
    Write-Host "OK: Ersparnis $($open.WorkingMB - $released.WorkingMB) MB Arbeitssatz, $($open.PrivateMB - $released.PrivateMB) MB privat"

    # wieder oeffnen: die Oberflaeche laedt neu
    $r = Invoke-RestMethod -Method Post -Uri "$base/api/window/show" -Headers (NtHeaders) -Body "{}" -ContentType "application/json"
    if (-not $r.ok) { throw "Fenster erneut zeigen per API fehlgeschlagen" }
    $reloaded = $false
    for ($i = 0; $i -lt 60 -and -not $reloaded; $i++) {
      Start-Sleep -Seconds 1
      $reloaded = @(Select-String -Path $logFile -Pattern "Oberfl.che geladen").Count -ge 2
    }
    if (-not $reloaded) { throw "Fenster hat die Oberflaeche nach der Freigabe nicht wieder geladen" }
    Start-Sleep -Seconds 3
    if (Select-String -Path $logFile -Pattern "abgewiesen" -Quiet) { throw "Fenster hat nach der Freigabe keinen Zugriff mehr auf die Daten" }
    Write-Host "OK: nach der Freigabe wieder geoeffnet, Oberflaeche neu geladen ($(Format-Memory (Get-TreeMemory $winPid)))"
  }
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
  Remove-Item Env:NOVATALLY_WEBVIEW_RELEASE_SECONDS -ErrorAction SilentlyContinue
}
