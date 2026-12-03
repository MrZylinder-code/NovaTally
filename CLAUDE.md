# NovaTally – Hinweise für Claude

Ziele, Nicht-Ziele und Leitlinien stehen in `docs/GOAL.md` und `CONTRIBUTING.md`, der Release-Ablauf ebenfalls in `CONTRIBUTING.md`.

## Regeln
- Mit dem User, in Commits, UI und Doku: Deutsch.
- Änderungen nur per Pull Request, nie direkt auf `main` pushen. Das Repo ist öffentlich: keine Pfade, Adressen oder Daten aus dem Heimnetz einchecken.
- Claude mergt seine PRs selbst (`gh pr merge <nr> --squash --admin`), sobald die CI grün ist und die Review-Befunde erledigt sind; die Pflicht-Freigabe im Regelsatz „main schützen“ wird dabei als Admin umgangen. Danach bei neuer Version das Tag setzen und pushen (Release-Ablauf in `CONTRIBUTING.md`).
- Seit 2.0.0 ist NovaTally die C#-Anwendung unter `dotnet/`; nur sie wird ausgeliefert (Installer, Release). Der Python-Code (`novatally/`, `tests/`) bleibt vorerst nur für die Parität (`tools/parity.py`) im Repo und wird nicht mehr weiterentwickelt.
- Jede Änderung nach `main` erhöht die Version in `dotnet/NovaTally.Core/AppInfo.cs` **und** `novatally/__init__.py` (gekoppelt, ein Test prüft das) und bekommt einen Abschnitt in `CHANGELOG.md` (Feature → Minor, Fix → Patch). Die Versionsnummer steht im PR-Titel.
- Die Windows-Teile (Tray, Fenster, Prozesse, Autostart, Installer) lassen sich hier nicht ausführen. Sie prüft die CI unter Windows (Jobs „.NET (windows-latest)“ und „Windows-Setup bauen“).

## Prüfen
C# (SDK lokal in `~/.dotnet`, siehe `dotnet/README.md`):
```bash
~/.dotnet/dotnet build dotnet/NovaTally.sln -m:2 && ~/.dotnet/dotnet test dotnet/NovaTally.sln --no-build
~/.dotnet/dotnet run --project dotnet/NovaTally.Cli -- serve --demo --headless   # Demo-Daten auf http://127.0.0.1:47815
TZ=Europe/Berlin python3 tools/parity.py       # gleiche Ergebnisse wie Python?
python3 tools/ui_check.py                      # Oberfläche im Chromium, keine JavaScript-Fehler
python3 tools/release_check.py                 # Release-Workflows, Übergang von 1.7.0 (braucht Tag v1.7.0)
```
Python (nur noch Vergleichsmaßstab für die Parität):
```bash
python3 -m unittest discover -s tests -q     # ~10 s
```
Der Stop-Hook (`.claude/hooks/stop-check.sh`) führt Syntaxprüfung und Tests aus (bei Änderungen unter `dotnet/` und vorhandenem `~/.dotnet/dotnet` auch `dotnet build`/`dotnet test`), sobald sich Code geändert hat, und schickt dich bei Rot zurück.
