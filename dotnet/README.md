# NovaTally 2.0 (C#)

Neuschreibung von NovaTally in C# (.NET 10). Ziel: dieselben Funktionen, dieselbe Oberfläche und **dieselben
Daten** wie 1.x (Python) – aber als normale .NET-Anwendung statt PyInstaller-EXE. Bis zum Umstieg auf 2.0.0
liegt der C#-Teil neben dem Python-Code; Änderungen nur hier erhöhen die Version nicht.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `NovaTally.Core` | plattformneutral, unter Linux testbar: `Config` (Datenordner, `NOVATALLY_DATA`, Übernahme von „Spielzeit“), `Data/Database` (Schema, Migrationen, alle Funktionen von `db.py`), `Stats` (`stats.py`), `Backup` (`backup.py`), `Demo` (`demo.py`), `LocalTime` (lokale Zeit wie Pythons `datetime`), `PyPath` (`norm_path`) |
| `NovaTally.Tests` | xUnit, läuft unter Linux und Windows. `Fixtures/schema-*.db`: Datenbanken der Schema-Stände v1.0/v1.4/v1.6/v1.7, erzeugt mit `Fixtures/make_fixtures.py` aus dem `db.py` der jeweiligen Version |
| `NovaTally.Cli` | Hilfswerkzeug für den Paritätsvergleich (`dump`, `demo`, `edit`, `migrate`) |

Später kommen `NovaTally.Server` (Kestrel, gleiche API) und `NovaTally.App` (WinForms, Tray, WebView2) dazu.

Wichtige Festlegungen:
- **Gleiche Datenbank:** Tabellen, Spalten, Typen und Werte wie `novatally/db.py` (Zeitstempel ganze Unix-Sekunden,
  Einstellungen als JSON). NovaTally 1.x liest eine von C# geänderte Datei ohne Weiteres.
- **Gleiche Zahlen:** Die Auswertungen liefern `JsonObject`s mit denselben Schlüsseln (snake_case) wie Python. Gerechnet
  wird wie dort mit `double`, gerundet wie Pythons `round()` (halbe zur geraden Zahl). Lokale Zeit folgt CPython auch in
  den Sonderfällen der Zeitumstellung (nicht existierende Uhrzeit → Versatz vor der Umstellung, doppelte → die frühere).
- **Zeitzone injizierbar:** `Stats`, `Backup`, `Demo` nehmen optional eine `LocalTime`; ohne Angabe die des Rechners
  (unter Linux aus `TZ`, wie Python). Die Tests verwenden fest Europe/Berlin.

## Bauen und testen

SDK lokal in `~/.dotnet` (offizielles `dotnet-install.sh --channel 10.0 --install-dir ~/.dotnet`), keine Systeminstallation:

```bash
~/.dotnet/dotnet build dotnet/NovaTally.sln -m:2
~/.dotnet/dotnet test dotnet/NovaTally.sln --no-build
```

Der Stop-Hook baut und testet zusätzlich, wenn sich etwas unter `dotnet/` geändert hat und `~/.dotnet/dotnet` existiert.
Die CI (Job „.NET“ in `.github/workflows/tests.yml`) baut und testet unter Linux (TZ=Europe/Berlin) und Windows.

## Parität mit Python

```bash
python3 tools/parity.py            # baut NovaTally.Cli (Release) und vergleicht
python3 tools/parity.py --keep     # Datenbanken zum Nachsehen behalten
```

Für drei feste Zeitpunkte (kurz nach Sommerzeitbeginn, kurz nach Sommerzeitende, Anfang Dezember) und Zeitzone
Europe/Berlin vergleicht das Skript das JSON von Python und C# für `overview` (alle Zeiträume und ein ungültiger),
`games_list`, `game_detail` (jedes Spiel einschließlich zusammengeführter und eines fehlenden), `sessions_list`,
`status_running`, `weekly_review`, `weekly_due`, Farbplätze, Sicherungen, „vorher gespielt“ und Einstellungen – auf

1. der Demo-DB von Python (`demo.fill(seed=42)` + laufende Sitzung),
2. derselben DB nach typischen Änderungen durch C# (zusammenführen, nachtragen über die Zeitumstellung, bearbeiten,
   löschen, ausblenden, Sicherungen …) – Python muss sie lesen können,
3. der Demo-DB von C# (eigener Zufall),
4. jeder Fixture im alten Schema nach dem Ergänzen durch C#.

Zahlen werden numerisch verglichen (Ganzzahl und Gleitkomma gleichwertig, Toleranz 1e-6). Da alle Werte Summen ganzer
Sekunden sind, ist der Vergleich praktisch exakt. Die CI führt `parity.py` unter Linux aus.
