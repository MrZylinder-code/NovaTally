# Mitmachen bei NovaTally

Danke, dass du helfen möchtest! Alle Änderungen kommen über **Pull Requests**. Direkt auf `main` wird nicht gepusht.

## Ablauf

1. **Forken** (Button „Fork“ oben rechts auf GitHub) und deinen Fork klonen.
2. Einen **Branch** anlegen, z. B. `git switch -c erkennung-ea-app`.
3. Änderung machen und **Tests ausführen** (.NET 10 SDK nötig):
   ```bash
   dotnet build dotnet/NovaTally.sln && dotnet test dotnet/NovaTally.sln --no-build
   ```
4. Committen (gerne auf Deutsch, kurz und beschreibend) und den Branch in deinen Fork pushen.
5. Auf GitHub einen **Pull Request** gegen `main` öffnen und die Vorlage ausfüllen.

Jeder Pull Request wird automatisch unter Windows und Linux getestet; unter Windows werden probeweise der
Programmordner und die Installer gebaut, installiert und gestartet. Gemergt wird erst, wenn die Tests grün sind und jemand den PR geprüft hat.

## Lokal starten

```bash
dotnet run --project dotnet/NovaTally.Cli -- serve --demo --headless   # Demo-Daten, ohne Tray, dann http://127.0.0.1:47815 öffnen
```

Unter Windows baut `build.bat` den Programmordner `dist\NovaTally\` (und mit Inno Setup den Installer);
`dist\NovaTally\NovaTally.exe --demo` startet die App mit Tray und Fenster und Beispieldaten.

## Leitlinien

- **Datenschutz zuerst:** Keine Telemetrie, keine Konten, keine Cloud. Verbindungen nach außen gibt es nur für die
  Steam-Coverbilder und die Update-Suche bei GitHub (nur auf Klick oder ausdrücklich eingeschaltet, ohne
  persönliche Daten). Weitere Verbindungen nach außen werden nicht angenommen.
- **Kernlogik plattformneutral** in `NovaTally.Core` bzw. `NovaTally.Server` (unter Linux testbar); Windows-Teile
  (Registry, Prozesse, Tray, Fenster) hinter Schnittstellen, umgesetzt in `NovaTally.App`. Keine neuen NuGet-Pakete
  ohne guten Grund.
- **Gleiches Verhalten wie 1.x:** Solange der Python-Code noch im Repo liegt, prüft `tools/parity.py`, dass C# für
  dieselbe Datenbank dieselben Ergebnisse liefert.
- **Oberfläche ohne Frameworks und ohne CDN:** Vanilla JS, eigene SVG-Diagramme. Texte auf Deutsch.
- **Neue Erkennungsregeln** (Launcher, ignorierte Programme) bitte mit einem Test in `dotnet/NovaTally.Tests`.
- **Nicht-Ziele** (siehe `docs/GOAL.md`): Freundesliste, Chat, Screenshots, Overlay, Cloud-Sync, Achievements.

## Neue Version veröffentlichen (nur Maintainer)

1. Die Version in `dotnet/NovaTally.Core/AppInfo.cs` erhöhen (z. B. `2.1.0`) – daraus entstehen Datei- und
   Produktversion der EXE und die Version des Installers –, dieselbe Version in `novatally/__init__.py` (ein Test
   prüft das, solange der Python-Code noch da ist) und in `CHANGELOG.md` einen Abschnitt `## 2.1.0` ergänzen.
   Alles per Pull Request nach `main`. Dessen CI baut im Job „Windows-Setup bauen“ schon genau das, was das Release
   veröffentlicht (Artefakt `NovaTally-2.0-setup`), und testet Installation, Updates und Deinstallation.
2. Auf dem gemergten Stand das Tag setzen und pushen:
   ```bash
   git tag v2.1.0
   git push origin v2.1.0
   ```
3. Der Workflow „Release“ prüft, dass Tag und Version zusammenpassen, baut und testet die C#-Lösung, erzeugt den
   Programmordner (`tools/publish_app.ps1`), startet ihn probeweise, baut und testet `NovaTally-Setup.exe` und
   `NovaTally-WebSetup.exe` und veröffentlicht unter *Releases* (`tools/release_assets.ps1`):
   `NovaTally-Setup.exe`, `NovaTally-WebSetup.exe` und `NovaTally-portable.zip`, je mit `.sha256`, dazu den Text aus
   dem Changelog.

   Die Namen `NovaTally-Setup.exe` und `NovaTally-Setup.exe.sha256` nicht ändern: Darüber aktualisieren sich NovaTally
   1.8.0 und 2.x (`Updater.SetupName`) und der Web-Installer. Ein Asset `NovaTally.exe` gibt es seit 2.0 nicht mehr;
   NovaTally 1.7.0 bietet dann statt „Jetzt aktualisieren“ den Download an (`tools/release_check.py` prüft das).

## Fehler melden

Bitte ein Issue öffnen mit Windows-Version, Spiel und Launcher sowie den letzten Zeilen aus
`%APPDATA%\NovaTally\novatally.log`. Vorher prüfen, ob die Datei persönliche Pfade enthält, die du nicht teilen möchtest.
