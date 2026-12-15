# Gemeinsame Hilfe fuer die Windows-Testskripte: Kopfzeilen fuer Aufrufe an die laufende NovaTally-Instanz.
# Ab 2.3.2 verlangt die API ausser "X-NovaTally: 1" den Zugriffsschluessel der Instanz. Er steht samt Port in
# instance.json im Datenordner (NOVATALLY_DATA bzw. %APPDATA%\NovaTally, im Demo-Modus im Unterordner "demo").
# Aeltere Versionen schreiben die Datei nicht und brauchen keinen Schluessel.
# Einbinden:  . (Join-Path $PSScriptRoot "nt_api.ps1")      Aufruf:  -Headers (NtHeaders)

function NtToken {
  $root = if ($env:NOVATALLY_DATA) { $env:NOVATALLY_DATA } else { Join-Path $env:APPDATA "NovaTally" }
  # Liegen Angaben in beiden Ordnern (Rest eines hart beendeten Laufs), gilt die neuere Datei
  $newest = $null
  foreach ($dir in @($root, (Join-Path $root "demo"))) {
    $item = Get-Item -LiteralPath (Join-Path $dir "instance.json") -ErrorAction SilentlyContinue
    if ($item -and (-not $newest -or $item.LastWriteTimeUtc -gt $newest.LastWriteTimeUtc)) { $newest = $item }
  }
  if (-not $newest) { return $null }
  try { return (Get-Content -LiteralPath $newest.FullName -Raw | ConvertFrom-Json).token } catch { return $null }
}

function NtHeaders {
  $h = @{ "X-NovaTally" = "1" }
  for ($try = 0; $try -lt 25; $try++) {
    $token = NtToken
    if ($token) { $h["X-NovaTally-Token"] = $token; break }
    # Keine Angaben: eine Version bis 2.3.1 (dann genuegt X-NovaTally) - oder die Instanz schreibt sie gerade
    $auth = $false
    try { $auth = [bool](Invoke-RestMethod -Uri "http://127.0.0.1:47815/api/ping" -Headers $h -TimeoutSec 2).auth } catch { }
    if (-not $auth) { break }
    Start-Sleep -Milliseconds 200
  }
  return $h
}
