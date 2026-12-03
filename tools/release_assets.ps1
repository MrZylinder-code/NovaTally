# Stellt die Release-Dateien zusammen (nach publish_app.ps1 und build_installer.ps1) - in der CI (Job "Windows-Setup
# bauen") genauso wie in release.yml:
#   dist\NovaTally-Setup.exe, dist\NovaTally-WebSetup.exe, dist\NovaTally-portable.zip (Programmordner),
#   je mit .sha256, dazu dist\release-notes.md (Abschnitt aus CHANGELOG.md + Installation + Pruefsummen).
# Kein NovaTally.exe als einzelnes Asset mehr: NovaTally 1.7.0 meldet dann "installable: false" und bietet statt
# "Jetzt aktualisieren" den Download an (geprueft von tools/release_check.py).
# Aufruf:  pwsh tools/release_assets.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$version = & (Join-Path $PSScriptRoot "version.ps1")
foreach ($f in @("dist\NovaTally-Setup.exe", "dist\NovaTally-WebSetup.exe", "dist\NovaTally\NovaTally.exe")) {
  if (-not (Test-Path $f)) { throw "$f fehlt" }
}

# Portable Variante: der Programmordner als ZIP (Ordner "NovaTally" darin)
$zip = "dist\NovaTally-portable.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path "dist\NovaTally" -DestinationPath $zip -CompressionLevel Optimal

$assets = @("NovaTally-Setup.exe", "NovaTally-WebSetup.exe", "NovaTally-portable.zip")
$hashes = @{}
foreach ($a in $assets) {
  $hashes[$a] = (Get-FileHash "dist\$a" -Algorithm SHA256).Hash.ToLower()
  "$($hashes[$a])  $a" | Out-File -Encoding ascii "dist\$a.sha256"
  Write-Host "$a  $([math]::Round((Get-Item "dist\$a").Length / 1MB, 1)) MB  $($hashes[$a])"
}

$changelog = Get-Content CHANGELOG.md -Raw -Encoding utf8
$m = [regex]::Match($changelog, "(?ms)^## $([regex]::Escape($version))\s*\r?\n(.*?)(?=^## |\z)")
if (-not $m.Success) { throw "Kein Abschnitt '## $version' in CHANGELOG.md" }
$neu = $m.Groups[1].Value.Trim()
# Alles vor "### Installation" zeigt NovaTally in der Update-Suche an (auch 1.x) - der Hinweis fuer 1.x gehoert davor.
@"
$neu

**Von NovaTally 1.x:** einmal *NovaTally-Setup.exe* herunterladen und über die vorhandene Installation installieren
(einfach drüber, vorher nichts deinstallieren). Spielzeiten, Einstellungen und Autostart bleiben erhalten.

### Installation
- **Empfohlen: NovaTally-Setup.exe** herunterladen und ausführen. Der Installer prüft die Voraussetzungen,
  lässt dich den Ordner wählen, installiert NovaTally und legt Startmenü-Eintrag und Autostart an.
  Keine Administratorrechte nötig. Eine ältere Installation (auch 1.x) wird dabei einfach aktualisiert.
- **Web-Installer:** NovaTally-WebSetup.exe ist nur wenige MB groß. Er lädt beim Installieren den neuesten
  NovaTally-Setup.exe (Internet nötig), prüft dessen Prüfsumme und führt ihn aus – praktisch zum Weitergeben.
- **Ohne Installation:** NovaTally-portable.zip an einen festen Ort entpacken (z. B. ``C:\Tools\NovaTally``) und
  ``NovaTally.exe`` starten. Zum Aktualisieren das neue ZIP darüber entpacken; *Jetzt aktualisieren* in NovaTally
  installiert die neue Version stattdessen regulär (nach ``%LOCALAPPDATA%\Programs\NovaTally``).

Voraussetzungen: Windows 10 oder 11 (64 Bit). .NET muss nicht installiert sein, es ist enthalten. Für das
NovaTally-Fenster wird Microsoft WebView2 genutzt (bei Windows 11 vorhanden; der Installer bietet es sonst an).
Warnt Windows SmartScreen, auf *Weitere Informationen* → *Trotzdem ausführen* klicken (die Dateien sind noch nicht
digital signiert). Daten liegen unter ``%APPDATA%\NovaTally``.
Bereits installiert? *Einstellungen → Updates → Nach Updates suchen* erledigt das Update.

### Prüfsummen (SHA-256)
- NovaTally-Setup.exe: ``$($hashes["NovaTally-Setup.exe"])``
- NovaTally-WebSetup.exe: ``$($hashes["NovaTally-WebSetup.exe"])``
- NovaTally-portable.zip: ``$($hashes["NovaTally-portable.zip"])``

Prüfen in PowerShell: ``Get-FileHash .\NovaTally-Setup.exe -Algorithm SHA256``
"@ | Out-File -Encoding utf8 dist\release-notes.md
Get-Content dist\release-notes.md -Encoding utf8
