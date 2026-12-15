# Prueft den Autostart der C#-App (NovaTally 2.0) am echten Run-Schluessel:
#  - erster Start (leerer Datenordner) schaltet den Autostart ein und zeigt auf diese EXE
#  - an/aus ueber die API (wie der Schalter in den Einstellungen) aendert den Run-Schluessel wirklich
# Ein vorher vorhandener Eintrag "NovaTally" wird am Ende wiederhergestellt, sonst entfernt.
# Aufruf:  pwsh tools/autostart_test.ps1 -Exe dist-cs\NovaTally\NovaTally.exe
param([string]$Exe = "dist-cs\NovaTally\NovaTally.exe")
$ErrorActionPreference = "Stop"

$exePath = (Resolve-Path $Exe).Path
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$before = (Get-ItemProperty -Path $runKey -Name NovaTally -ErrorAction SilentlyContinue).NovaTally
$data = Join-Path ([System.IO.Path]::GetTempPath()) ("novatally-autostart-" + [guid]::NewGuid())
$env:NOVATALLY_DATA = $data
$headers = @{ "X-NovaTally" = "1" }
. (Join-Path $PSScriptRoot "nt_api.ps1")  # NtHeaders: dazu der Zugriffsschluessel der laufenden Instanz
$base = "http://127.0.0.1:47815"
function RunValue { (Get-ItemProperty -Path $runKey -Name NovaTally -ErrorAction SilentlyContinue).NovaTally }
function Settings($body) {
  Invoke-RestMethod -Method Post -Uri "$base/api/settings" -Headers (NtHeaders) -Body ($body | ConvertTo-Json) -ContentType "application/json" | Out-Null
}

if ($before) { Remove-ItemProperty -Path $runKey -Name NovaTally }
$p = Start-Process -FilePath $exePath -ArgumentList "--headless" -PassThru
try {
  $ping = $null
  for ($i = 0; $i -lt 30 -and -not $ping; $i++) {
    Start-Sleep -Seconds 1
    try { $ping = Invoke-RestMethod -Uri "$base/api/ping" -Headers $headers } catch { }
  }
  if (-not $ping) { throw "EXE antwortet nicht" }
  $expected = "`"$exePath`" --autostart"
  $v = RunValue
  if ($v -ne $expected) { throw "Erster Start: Autostart erwartet '$expected', gefunden '$v'" }
  Write-Host "OK: erster Start schaltet den Autostart ein: $v"
  $s = Invoke-RestMethod -Uri "$base/api/settings" -Headers (NtHeaders)
  if (-not $s.autostart -or -not $s.autostart_supported) { throw "Einstellungen melden den Autostart nicht: $($s | ConvertTo-Json -Compress)" }

  Settings @{ autostart = $false }
  if (RunValue) { throw "Autostart aus: Eintrag ist noch da" }
  if ((Invoke-RestMethod -Uri "$base/api/settings" -Headers (NtHeaders)).autostart) { throw "API meldet Autostart noch an" }
  Write-Host "OK: Autostart aus ueber die API entfernt den Eintrag"

  Settings @{ autostart = $true }
  $v = RunValue
  if ($v -ne $expected) { throw "Autostart an: erwartet '$expected', gefunden '$v'" }
  Write-Host "OK: Autostart an ueber die API setzt den Eintrag wieder"
} finally {
  try { Invoke-RestMethod -Method Post -Uri "$base/api/quit" -Headers (NtHeaders) -Body "{}" -ContentType "application/json" | Out-Null } catch { }
  if (-not $p.WaitForExit(20000)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
  Remove-ItemProperty -Path $runKey -Name NovaTally -ErrorAction SilentlyContinue
  if ($before) { Set-ItemProperty -Path $runKey -Name NovaTally -Value $before }
  $log = Join-Path $data "novatally.log"
  if (Test-Path $log) { Write-Host "--- Log:"; Get-Content $log | Select-Object -Last 12 }
  Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue
  Remove-Item Env:\NOVATALLY_DATA -ErrorAction SilentlyContinue
}
