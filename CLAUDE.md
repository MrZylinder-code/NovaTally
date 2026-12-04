# NovaTally – Hinweise für Claude

Ziele, Nicht-Ziele und Leitlinien stehen in `docs/GOAL.md` und `CONTRIBUTING.md`, der Release-Ablauf ebenfalls in `CONTRIBUTING.md`.

Gibt es eine lokale `NAECHSTE-SESSION.md` (nicht im Git), sie zuerst lesen: Sie enthält Stand und offene Punkte.

## Regeln
- AFK-Erkennung ist vom User zurückgestellt: nur auf ausdrücklichen Wunsch angehen. Nie in Spielprozesse eingreifen.
- Mit dem User, in Commits, UI und Doku: Deutsch.
- Änderungen nur per Pull Request, nie direkt auf `main` pushen. Das Repo ist öffentlich: keine Pfade, Adressen oder Daten aus dem Heimnetz einchecken.
- Claude mergt seine PRs selbst (`gh pr merge <nr> --squash --admin`), sobald die CI grün ist und die Review-Befunde erledigt sind; die Pflicht-Freigabe im Regelsatz „main schützen“ wird dabei als Admin umgangen. Danach bei neuer Version das Tag setzen und pushen (Release-Ablauf in `CONTRIBUTING.md`).
- NovaTally ist seit 2.0.0 eine C#-Anwendung (.NET 10) unter `dotnet/`. Die Oberfläche liegt in `dotnet/NovaTally.Server/web/`. Der Python-Code von 1.x ist entfernt (Historie und Tags bis v1.7.0 enthalten ihn).
- Jede Änderung am ausgelieferten Programm (Code, Oberfläche, Installer) erhöht die Version in `dotnet/NovaTally.Core/AppInfo.cs` und bekommt einen Abschnitt in `CHANGELOG.md` (Feature → Minor, Fix → Patch); die Versionsnummer steht im PR-Titel. Reine Änderungen an Tests, CI, Werkzeugen oder Doku erhöhen sie nicht.
- Die Windows-Teile (Tray, Fenster, Prozesse, Autostart, Installer) lassen sich hier nicht ausführen. Sie prüft die CI unter Windows (Jobs „.NET (windows-latest)“ und „Windows-Setup bauen“).

## Prüfen
C# (SDK lokal in `~/.dotnet`, siehe `dotnet/README.md`):
```bash
~/.dotnet/dotnet build dotnet/NovaTally.sln -m:2 && ~/.dotnet/dotnet test dotnet/NovaTally.sln --no-build
~/.dotnet/dotnet run --project dotnet/NovaTally.Cli -- serve --demo --headless   # Demo-Daten auf http://127.0.0.1:47815
python3 tools/ui_check.py                      # Oberfläche im Chromium, keine JavaScript-Fehler
python3 tools/release_check.py                 # Release-Workflows, Übergang von 1.7.0 (braucht Tag v1.7.0)
```
Der Stop-Hook (`.claude/hooks/stop-check.sh`) führt bei Änderungen unter `dotnet/` (und vorhandenem `~/.dotnet/dotnet`) `dotnet build`/`dotnet test` aus und schickt dich bei Rot zurück.
