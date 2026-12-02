# NovaTally – Hinweise für Claude

Ziele, Nicht-Ziele und Leitlinien stehen in `docs/GOAL.md` und `CONTRIBUTING.md`, der Release-Ablauf ebenfalls in `CONTRIBUTING.md`.

## Regeln
- Mit dem User, in Commits, UI und Doku: Deutsch.
- Änderungen nur per Pull Request, nie direkt auf `main` pushen. Das Repo ist öffentlich: keine Pfade, Adressen oder Daten aus dem Heimnetz einchecken.
- Claude mergt seine PRs selbst (`gh pr merge <nr> --squash --admin`), sobald die CI grün ist und die Review-Befunde erledigt sind; die Pflicht-Freigabe im Regelsatz „main schützen“ wird dabei als Admin umgangen. Danach bei neuer Version das Tag setzen und pushen (Release-Ablauf in `CONTRIBUTING.md`).
- Jede Änderung nach `main` erhöht die Version in `novatally/__init__.py` und bekommt einen Abschnitt in `CHANGELOG.md` (Feature → Minor, Fix → Patch). Die Versionsnummer steht im PR-Titel.
- Ausnahme NovaTally 2.0 (C#, Neuschreibung unter `dotnet/`): Änderungen nur unter `dotnet/` (plus zugehörige CI, `tools/parity.py`, Doku) erhöhen die Version **nicht** und brauchen keinen CHANGELOG-Abschnitt; sie erscheinen erst mit dem Umstieg als 2.0.0.
- Die Windows-Teile (psutil, Tray, Autostart) lassen sich hier nicht ausführen. Sie prüft die CI unter Windows.

## Prüfen
```bash
python3 -m unittest discover -s tests -q     # ~7 s
python3 NovaTally.pyw --demo --headless      # Demo-Daten auf http://127.0.0.1:47815
```
C# (NovaTally 2.0, SDK lokal in `~/.dotnet`, siehe `dotnet/README.md`):
```bash
~/.dotnet/dotnet build dotnet/NovaTally.sln -m:2 && ~/.dotnet/dotnet test dotnet/NovaTally.sln --no-build
TZ=Europe/Berlin python3 tools/parity.py       # gleiche Ergebnisse wie Python?
```
Der Stop-Hook (`.claude/hooks/stop-check.sh`) führt Syntaxprüfung und Tests aus (bei Änderungen unter `dotnet/` und vorhandenem `~/.dotnet/dotnet` auch `dotnet build`/`dotnet test`), sobald sich Code geändert hat, und schickt dich bei Rot zurück.
