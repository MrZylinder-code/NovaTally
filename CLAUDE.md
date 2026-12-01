# NovaTally – Hinweise für Claude

Ziele, Nicht-Ziele und Leitlinien stehen in `docs/GOAL.md` und `CONTRIBUTING.md`, der Release-Ablauf ebenfalls in `CONTRIBUTING.md`.

## Regeln
- Mit dem User, in Commits, UI und Doku: Deutsch.
- Änderungen nur per Pull Request, nie direkt auf `main` pushen. Das Repo ist öffentlich: keine Pfade, Adressen oder Daten aus dem Heimnetz einchecken.
- Jede Änderung nach `main` erhöht die Version in `novatally/__init__.py` und bekommt einen Abschnitt in `CHANGELOG.md` (Feature → Minor, Fix → Patch). Die Versionsnummer steht im PR-Titel.
- Die Windows-Teile (psutil, Tray, Autostart) lassen sich hier nicht ausführen. Sie prüft die CI unter Windows.

## Prüfen
```bash
python3 -m unittest discover -s tests -q     # ~7 s
python3 NovaTally.pyw --demo --headless      # Demo-Daten auf http://127.0.0.1:47815
```
Der Stop-Hook (`.claude/hooks/stop-check.sh`) führt Syntaxprüfung und Tests aus, sobald sich Code geändert hat, und schickt dich bei Rot zurück.
