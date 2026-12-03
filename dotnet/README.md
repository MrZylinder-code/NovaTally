# NovaTally 2.0 (C#)

Neuschreibung von NovaTally in C# (.NET 10). Ziel: dieselben Funktionen, dieselbe Oberfläche und **dieselben
Daten** wie 1.x (Python) – aber als normale .NET-Anwendung statt PyInstaller-EXE. Seit 2.0.0 wird nur noch diese
Version ausgeliefert; der Python-Code bleibt vorerst als Vergleichsmaßstab für die Parität im Repo.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `NovaTally.Core` | plattformneutral, unter Linux testbar: `Config` (Datenordner, `NOVATALLY_DATA`, Übernahme von „Spielzeit“), `Data/Database` (Schema, Migrationen, alle Funktionen von `db.py`), `Stats` (`stats.py`), `Backup` (`backup.py`), `Demo` (`demo.py`), `LocalTime` (lokale Zeit wie Pythons `datetime`), `PyPath` (`norm_path`), `Library/GameLibrary` (`library.py`: Steam, Steam-Spielzeit, Epic, GOG, Ubisoft, GGG, installierte Programme, Spieleordner; Registry und Laufwerke austauschbar), `Art`/`IconFetcher` (`art.py`: Cover, Symbole, eigenes PNG), `ExeIcon` (Programmsymbol, nur Windows), `Updater` (`updater.py`: Release prüfen, Prüfsumme, Ausweichweg), `Py`/`PyJson`/`PyOsPath` (Python-Verhalten: `int()`, `str()`, `round()`, `json.dumps`, `os.path`), `Tracking/Tracker` (`tracker.py`, Prozessquelle und Uhr austauschbar) und `WindowsProcessSource` (`QueryFullProcessImageName`), `Desktop/TrayText`/`TrayModel`/`TrayIconArt`/`WindowCloseLogic` (`tray.py`, `window.py`: Tooltip, Pausen-Erinnerung, Symbol, Schließen), `Desktop/RunKeyAutostart` (`autostart.py`), `FileLog` (`novatally.log`) |
| `NovaTally.Server` | der lokale Server (`server.py`): Kestrel nur auf 127.0.0.1, dieselben Routen, Statuscodes, Header und Fehlertexte; die Web-Oberfläche wird aus `novatally/web/` eingebettet (verlinkt, nicht kopiert). `ServerContext` mit Schnittstellen für Tracker, Prozesse, Autostart und Updates; `Instance` (Einzelinstanz, Fenster zeigen, beenden); `AppHost` (Startablauf wie `app.main`, Plattform und Tray/Fenster hinter `IAppPlatform`/`IAppShell`); `ReleaseUpdateService` (Update per Installer) |
| `NovaTally.App` | `NovaTally.exe` für Windows (`net10.0-windows`, WinForms): dünne Hülle um `AppHost` – `TrayShell` (Tray-Symbol, Menü, Hinweise), `MainWindow` (WebView2), `WindowsPlatform` (Registry, Prozesse, Starten, Browser). Baut auch unter Linux, läuft nur unter Windows |
| `NovaTally.Tests` | xUnit, läuft unter Linux und Windows. `Fixtures/schema-*.db`: Datenbanken der Schema-Stände v1.0/v1.4/v1.6/v1.7, erzeugt mit `Fixtures/make_fixtures.py` aus dem `db.py` der jeweiligen Version. `ServerFixture` startet einen echten Server auf einem freien Port |
| `NovaTally.Cli` | `serve` (Server wie `NovaTally.pyw --headless`, auch `--demo`) und Hilfswerkzeug für den Paritätsvergleich (`dump`, `demo`, `edit`, `migrate`, `library`, `tracker`) |

## Windows-App (`NovaTally.exe`)

```powershell
./tools/publish_app.ps1                        # = dotnet publish … -r win-x64 --self-contained -o dist/NovaTally
dist\NovaTally\NovaTally.exe                  # wie 1.x: Tray, Fenster, Tracker
dist\NovaTally\NovaTally.exe --demo           # Demo-Daten im Unterordner „demo“, es wird nichts erfasst
```

Ausgeliefert wird ein **Programmordner** (self-contained, kein Single-File, kein Trimming; ~140 MB, kein
vorinstalliertes .NET nötig), ohne `.pdb`/`.xml`. Datei- und Produktversion der EXE kommen aus `AppInfo.Version`
(`Directory.Build.props`), dazu Firma, Beschreibung und Symbol. `publish_app.ps1` legt `Programmdateien.txt` dazu: die
Liste der Dateien, von denen der Installer beim nächsten Update die nicht mehr vorhandenen löscht (damit nichts
Veraltetes liegen bleibt). Optionen wie 1.x: `--demo`, `--headless` (ohne Tray und Fenster), `--port N`, `--quit`
(laufende Instanz beenden, für den Installer), `--autostart` (beim Windows-Start: kein Fenster außer beim ersten Mal),
`--updated` (Neustart nach Update). Datenordner und Protokoll wie 1.x: `%APPDATA%\NovaTally\novatally.db` und
`novatally.log` (bzw. `NOVATALLY_DATA`).

Der Ablauf steckt in `AppHost` (plattformneutral, mit Fakes getestet) und folgt `app.main`: Einzelinstanz (zweiter Start
holt das Fenster nach vorn) → Übernahme „Spielzeit“ → Datenbank → Server → Datenbank vorbereiten → Kopie-Erkennung
(läuft nicht die installierte EXE: Hinweis und Wechsel) → Tracker → Autostart (erster Start: an; per Setup installiert:
Wahl des Installers; sonst nur reparieren) → tägliche Sicherung → Update-Prüfung → Tray und Fenster. Beim Beenden
schließt der Tracker die laufenden Sitzungen. Ein Neustart (Update, Wechsel zur Installation) nimmt `--headless`,
`--demo` und `--port` mit und startet erst, wenn der Port frei ist.

- **Fenster:** WebView2 (in Windows 10/11 enthalten), erst beim ersten Öffnen geladen. Schließen (X) versteckt es nur,
  beim ersten Mal mit Hinweis im Tray; beim Herunterfahren/Abmelden beendet NovaTally sich sofort und sauber. Fehlt
  WebView2, öffnet die Oberfläche im Browser (Edge als App-Fenster, sonst Standardbrowser).
- **Tray:** Symbol normal/pausiert, Tooltip mit laufendem Spiel (gekürzt nach UTF-16 wie Windows), Menü „NovaTally
  öffnen“, „Tracking pausieren“, „Beenden“, Pausen-Erinnerung einmal pro Sitzung.
- **Updates:** Der Installer aus dem Release wird nur mit stimmender Prüfsumme gestartet – still für die installierte
  Version und mit dem Autostart, wie er in NovaTally eingestellt ist; er beendet NovaTally und startet es danach neu.
  `NOVATALLY_SELFTEST_RESTART=1` löst wie in 1.x nach 3 s einen Neustart „wie nach einem Update“ aus (für die CI).
- **CI (Windows, Job „.NET“):** veröffentlichen, `NovaTally.exe --selfcheck <datei>` (Prozesse mit EXE-Pfad,
  Tray-Symbol, Autostart-Befehl, Bibliothek, WebView2), `tools/smoke_test.ps1`, `restart_test.ps1`,
  `autostart_test.ps1` (Run-Schlüssel an/aus über die API, wird aufgeräumt), `tracker_test.ps1` (Kopie von `ping.exe`
  als „Spiel“ in einem zusätzlichen Spieleordner → Sitzung über `/api/sessions`), `window_test.ps1` (eigenes Fenster
  „NovaTally“, zweiter Start zeigt es). Der Programmordner liegt als Artefakt `NovaTally-2-app` bei jedem Lauf.

## Installer und Release

- `installer/NovaTally.iss` (Inno Setup, `tools/build_installer.ps1`) installiert `dist\NovaTally\*` nach `{app}`
  (Standard `%LOCALAPPDATA%\Programs\NovaTally`). Gleiche AppId, Registry-Werte (`HKCU\Software\NovaTally`
  `InstallDir`/`InstallerAutostart`) und stillen Parameter wie 1.x – ein Update über 1.7.0 (Einzel-EXE) oder 1.8.0
  (Python-Programmordner) ersetzt die Programmdateien, Daten und Autostart bleiben. Vor dem Kopieren: laufendes
  NovaTally mit `--quit` beenden, dann Prozesse aus `{app}` hart; `_internal\`, `NovaTally.old.exe`/`.new.exe` und
  die Dateien aus der `Programmdateien.txt` der vorigen 2.x-Version löschen, die es in der neuen nicht mehr gibt (die
  übrigen überschreibt Setup – ein abgebrochenes Update lässt die alte Version startfähig). Deinstallieren entfernt auch
  `%APPDATA%\NovaTally\webview`.
- `tools/installer_test.ps1`: frisch, überinstallieren, stilles Update in beide Autostart-Richtungen, Deinstallation,
  Update über eine laufende v1.7.0 (Setup aus dem Release, Prüfsumme) und über eine laufende 1.8.0 (Python, in der CI
  aus `dec7a26` gebaut) – danach C#-Version, dieselben Sitzungen, Autostart auf `{app}\NovaTally.exe`, keine Reste.
- `tools/release_assets.ps1` erzeugt `NovaTally-Setup.exe`, `NovaTally-WebSetup.exe`, `NovaTally-portable.zip` mit
  `.sha256` und den Release-Text; `release.yml` lädt genau diese hoch, der CI-Job „Windows-Setup bauen“ baut dasselbe
  (Artefakt `NovaTally-2.0-setup`). `tools/release_check.py` prüft die Workflows und mit dem Updater von v1.7.0, dass
  1.7.0 ohne `NovaTally.exe` im Release auf den Download ausweicht.

## Server starten

```bash
~/.dotnet/dotnet run --project dotnet/NovaTally.Cli -- serve --demo --headless   # Demo-Daten auf http://127.0.0.1:47815
~/.dotnet/dotnet run --project dotnet/NovaTally.Cli -- serve --headless          # echte Daten (Datenordner wie 1.x)
~/.dotnet/dotnet run --project dotnet/NovaTally.Cli -- serve --quit              # laufende Instanz beenden
```

`serve` läuft immer ohne Fenster und Tray (`--headless` wird wie bei 1.x angenommen); die Oberfläche öffnet man im
Browser. Läuft schon eine Instanz, beendet sich ein zweiter Start sofort, ohne die Datenbank anzufassen. `serve` hat
keinen Tracker (der gehört zur Windows-App) – die Oberfläche weist darauf hin. Versteckte Optionen nur für den Vergleich: `--now <unix>`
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

Dazu kommen vier Szenen mit beiden Servern, den Bibliotheks-Parsern bzw. dem Tracker:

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
- **tracker** (je Zeitpunkt): dieselbe Folge von Prozess-Schnappschüssen und Zeitpunkten an `novatally.tracker.Tracker`
  und `NovaTally.Cli tracker` – mit Hilfsprogrammen, ignorierten Programmen (Launcher, Crash-Handler, Anti-Cheat),
  Unicode-Ordnern, Standby-Lücke, zu kurzer Sitzung, Pause, Ausblenden, manuellem Spiel (auch ohne lesbaren Pfad),
  „nur dieses Programm“ (LoL-Vorgabe, eigene Wahl), Zusammenführen während des Spielens und offenen Sitzungen am Ende.
  Danach werden alle Tabellen beider Datenbanken verglichen.

## Oberfläche im Browser

```bash
python3 tools/ui_check.py [--out <ordner>]    # C#-Server mit Demo-Daten in headless Chromium
python3 tools/ui_check.py --python            # zum Vergleich der Python-Server
```

Öffnet Übersicht (mit Wochenrückblick), Spieleliste, Spielseite, Sitzungen und Einstellungen, schließt den
Wochenrückblick und meldet jeden JavaScript-Fehler, jede Fehlermeldung in der Konsole und jeden Fehler im Browser-Log
(z. B. CSP-Verstöße, fehlgeschlagene Anfragen). `--out` speichert Screenshots. Läuft in der CI unter Linux mit.
