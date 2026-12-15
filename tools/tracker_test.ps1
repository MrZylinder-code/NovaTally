# Ende-zu-Ende-Test des Trackers der C#-App (NovaTally 2.0) unter Windows:
#  - NovaTally mit leerem Datenordner starten (ohne Fenster)
#  - Spieleordner als zusaetzlichen Ordner eintragen; darin liegt eine kleine Test-EXE (Kopie von ping.exe)
#  - Test-EXE ueber eine Minute laufen lassen (kuerzere Sitzungen verwirft NovaTally), dann beenden
#  - die Sitzung muss ueber /api/sessions zu finden sein
# Der Autostart, den der erste Start einschaltet, wird am Ende wieder entfernt (bzw. wiederhergestellt).
# Aufruf:  pwsh tools/tracker_test.ps1 -Exe dist-cs\NovaTally\NovaTally.exe
param([string]$Exe = "dist-cs\NovaTally\NovaTally.exe", [int]$PlaySeconds = 75)
$ErrorActionPreference = "Stop"

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$before = (Get-ItemProperty -Path $runKey -Name NovaTally -ErrorAction SilentlyContinue).NovaTally
# Nicht unter %TEMP%: der ist auf den Runnern eine 8.3-Kurzform (RUNNER~1), Windows meldet den Prozesspfad aber lang
$parent = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { (Get-Location).Path }
$root = Join-Path $parent ("novatally-tracker-" + [guid]::NewGuid())
$data = Join-Path $root "Daten"
$games = Join-Path $root "Spiele"
$gameDir = Join-Path $games "TestSpiel"
New-Item -ItemType Directory -Force -Path $data, $gameDir | Out-Null
$gameExe = Join-Path $gameDir "TestSpiel.exe"
Copy-Item (Join-Path $env:SystemRoot "System32\PING.EXE") $gameExe
$env:NOVATALLY_DATA = $data
$headers = @{ "X-NovaTally" = "1" }
. (Join-Path $PSScriptRoot "nt_api.ps1")  # NtHeaders: dazu der Zugriffsschluessel der laufenden Instanz
$base = "http://127.0.0.1:47815"
$p = Start-Process -FilePath $Exe -ArgumentList "--headless" -PassThru
$game = $null
try {
  $ping = $null
  for ($i = 0; $i -lt 30 -and -not $ping; $i++) {
    Start-Sleep -Seconds 1
    try { $ping = Invoke-RestMethod -Uri "$base/api/ping" -Headers $headers } catch { }
  }
  if (-not $ping) { throw "EXE antwortet nicht" }
  $st = Invoke-RestMethod -Uri "$base/api/status" -Headers (NtHeaders)
  if (-not $st.tracking) { throw "Tracker laeuft nicht: $($st.tracker_note)" }
  $procs = Invoke-RestMethod -Uri "$base/api/processes" -Headers (NtHeaders)
  Write-Host "OK: Tracker laeuft; $(@($procs.processes).Count) Programme mit Pfad sichtbar"

  $body = @{ extra_folders = @($games) } | ConvertTo-Json
  Invoke-RestMethod -Method Post -Uri "$base/api/settings" -Headers (NtHeaders) -Body $body -ContentType "application/json" | Out-Null

  $game = Start-Process -FilePath $gameExe -ArgumentList "-n", ($PlaySeconds + 60), "127.0.0.1" -WindowStyle Hidden -PassThru
  $started = Get-Date
  $running = $null
  for ($i = 0; $i -lt 30 -and -not $running; $i++) {
    Start-Sleep -Seconds 1
    $running = @((Invoke-RestMethod -Uri "$base/api/status" -Headers (NtHeaders)).running) | Where-Object { $_.name -eq "TestSpiel" }
  }
  if (-not $running) { throw "Test-EXE wurde nicht als Spiel erkannt" }
  Write-Host "OK: TestSpiel.exe als Spiel erkannt (nach $([int]((Get-Date) - $started).TotalSeconds) s)"

  $rest = $PlaySeconds - ((Get-Date) - $started).TotalSeconds
  if ($rest -gt 0) { Start-Sleep -Seconds ([int][math]::Ceiling($rest)) }
  Stop-Process -Id $game.Id -Force
  $session = $null
  for ($i = 0; $i -lt 30 -and -not $session; $i++) {
    Start-Sleep -Seconds 1
    $session = @(Invoke-RestMethod -Uri "$base/api/sessions" -Headers (NtHeaders)) | ForEach-Object { $_ } |
      Where-Object { $_.game.name -eq "TestSpiel" -and -not $_.open } | Select-Object -First 1
  }
  if (-not $session) { throw "Keine abgeschlossene Sitzung fuer TestSpiel in /api/sessions" }
  $secs = $session.end - $session.start
  if ($secs -lt 60) { throw "Sitzung zu kurz: $secs s" }
  Write-Host "OK: Sitzung erfasst - TestSpiel, $secs s (Spiel-ID $($session.game.id))"
} finally {
  if ($game) { Stop-Process -Id $game.Id -Force -ErrorAction SilentlyContinue }
  try { Invoke-RestMethod -Method Post -Uri "$base/api/quit" -Headers (NtHeaders) -Body "{}" -ContentType "application/json" | Out-Null } catch { }
  if (-not $p.WaitForExit(20000)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
  Remove-ItemProperty -Path $runKey -Name NovaTally -ErrorAction SilentlyContinue
  if ($before) { Set-ItemProperty -Path $runKey -Name NovaTally -Value $before }
  $log = Join-Path $data "novatally.log"
  if (Test-Path $log) { Write-Host "--- Log:"; Get-Content $log | Select-Object -Last 15 }
  Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue
  Remove-Item Env:\NOVATALLY_DATA -ErrorAction SilentlyContinue
}
