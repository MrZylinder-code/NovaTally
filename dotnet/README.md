# NovaTally 2.0 (C#)

Neuschreibung von NovaTally in C# (.NET 10). Ziel: dieselben Funktionen, dieselbe Oberfläche und **dieselben
Daten** wie 1.x (Python) – aber als normale .NET-Anwendung statt PyInstaller-EXE. Bis zum Umstieg auf 2.0.0
liegt der C#-Teil neben dem Python-Code; Änderungen nur hier erhöhen die Version nicht.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `NovaTally.Core` | plattformneutral, unter Linux testbar: `Config` (Datenordner, `NOVATALLY_DATA`, Übernahme von „Spielzeit“), `Data/Database` (Schema, Migrationen, alle Funktionen von `db.py`), `Stats` (`stats.py`), `Backup` (`backup.py`), `Demo` (`demo.py`), `LocalTime` (lokale Zeit wie Pythons `datetime`), `PyPath` (`norm_path`), `Library/GameLibrary` (`library.py`: Steam, Steam-Spielzeit, Epic, GOG, Ubisoft, GGG, installierte Programme, Spieleordner; Registry und Laufwerke austauschbar), `Art`/`IconFetcher` (`art.py`: Cover, Symbole, eigenes PNG), `ExeIcon` (Programmsymbol, nur Windows), `Updater` (`updater.py`: Release prüfen, Prüfsumme, Ausweichweg), `Py`/`PyJson`/`PyOsPath` (Python-Verhalten: `int()`, `str()`, `round()`, `json.dumps`, `os.path`) |
| `NovaTally.Server` | der lokale Server (`server.py`): Kestrel nur auf 127.0.0.1, dieselben Routen, Statuscodes, Header und Fehlertexte; die Web-Oberfläche wird aus `novatally/web/` eingebettet (verlinkt, nicht kopiert). `ServerContext` mit Schnittstellen für Tracker, Prozesse, Autostart und Updates, die Lauf 3 (Windows-App) füllt; `Instance` (Einzelinstanz, Fenster zeigen, beenden) |
| `NovaTally.Tests` | xUnit, läuft unter Linux und Windows. `Fixtures/schema-*.db`: Datenbanken der Schema-Stände v1.0/v1.4/v1.6/v1.7, erzeugt mit `Fixtures/make_fixtures.py` aus dem `db.py` der jeweiligen Version. `ServerFixture` startet einen echten Server auf einem freien Port |
| `NovaTally.Cli` | `serve` (Server wie `NovaTally.pyw --headless`, auch `--demo`) und Hilfswerkzeug für den Paritätsvergleich (`dump`, `demo`, `edit`, `migrate`, `library`) |

Später kommt `NovaTally.App` (WinForms, Tray, WebView2, Tracker) dazu.

## Server starten

```bash
~/.dotnet/dotnet run --project dotnet/NovaTally.Cli -- serve --demo --headless   # Demo-Daten auf http://127.0.0.1:47815
~/.dotnet/dotnet run --project dotnet/NovaTally.Cli -- serve --headless          # echte Daten (Datenordner wie 1.x)
~/.dotnet/dotnet run --project dotnet/NovaTally.Cli -- serve --quit              # laufende Instanz beenden
```

`serve` läuft immer ohne Fenster und Tray (`--headless` wird wie bei 1.x angenommen); die Oberfläche öffnet man im
Browser. Läuft schon eine Instanz, beendet sich ein zweiter Start sofort, ohne die Datenbank anzufassen. Ein Tracker
fehlt noch (Lauf 3) – die Oberfläche weist darauf hin. Versteckte Optionen nur für den Vergleich: `--now <unix>`
(feste Uhrzeit), `--release-api <url>`, `--steam <ordner>`.

Bewusste Abweichungen vom Python-Server (in der Praxis ohne Folgen):
- `#` im Anfrageziel und ein ungültiger `Content-Length` werden von Kestrel schon auf Protokollebene mit 400
  abgewiesen (Python: 200 bzw. 500). Browser senden keine Fragmente.
- JSON mit `NaN`/`Infinity` oder einzelnen Surrogaten gilt als ungültig (Python nimmt es an).
- Eigene PNGs (Programmsymbole) sind anders komprimiert; Pixel und Größe sind gleich.
- Registry-Werte, die kein Text sind, werden übersprungen (Python würde mit dem Wert weiterrechnen oder abbrechen).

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

Dazu kommen drei Szenen mit beiden Servern bzw. den Bibliotheks-Parsern:

- **http-get** (je Zeitpunkt): Python-Server (`tools/parity_server.py`, mit fester Uhrzeit) und C#-Server
  (`NovaTally.Cli serve --now …`) auf Kopien derselben Demo-DB; jede GET- und HEAD-Route einschließlich ungültiger
  Parameter, Prozent-Kodierung, Sicherheitsprüfungen (Host, `X-NovaTally`), statischer Dateien, Bilder, CSV-Export und
  Update-Prüfung gegen eine nachgebildete GitHub-API. Verglichen werden Statuscode, sicherheitsrelevante Header und
  JSON bzw. Bytes.
- **http-post** (je Zeitpunkt): dieselbe Folge von POST-Aufrufen gegen beide Server – gültige und ungültige
  Eingaben (fehlende Felder, falsche Typen, zu große oder kaputte Anfragen), Umbenennen, Ausschließen, Zusammenführen,
  Nachtragen, Bearbeiten, Löschen, Bilder, Steam-Import, Einstellungen, Bibliothek. Danach werden alle Tabellen beider
  Datenbanken, die Namen der Sicherungen und die Bilddateien verglichen.
- **library**: alle Parser (VDF, ACF, `libraryfolders.vdf`, Steam, Steam-Spielzeit, Epic, Unterordner, installierte
  Programme, Gesamtscan, Zusammenfassung) auf dieselben Beispieldateien mit Grenzfällen (BOM, CRLF, Unicode,
  kaputte Dateien, Symlinks …): `NovaTally.Cli library` gegen `novatally/library.py`.

## Oberfläche im Browser

```bash
python3 tools/ui_check.py [--out <ordner>]    # C#-Server mit Demo-Daten in headless Chromium
python3 tools/ui_check.py --python            # zum Vergleich der Python-Server
```

Öffnet Übersicht (mit Wochenrückblick), Spieleliste, Spielseite, Sitzungen und Einstellungen, schließt den
Wochenrückblick und meldet jeden JavaScript-Fehler, jede Fehlermeldung in der Konsole und jeden Fehler im Browser-Log
(z. B. CSP-Verstöße, fehlgeschlagene Anfragen). `--out` speichert Screenshots. Läuft in der CI unter Linux mit.
