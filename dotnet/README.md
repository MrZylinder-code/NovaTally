# NovaTally (C#)

NovaTally ab 2.0 in C# (.NET 10): dieselben Funktionen, dieselbe Oberfläche und **dieselben Daten** wie 1.x (Python),
aber als normale .NET-Anwendung statt PyInstaller-EXE. Bis 2.0.0 hat ein Paritätsvergleich (`tools/parity.py`, in der
Git-Historie) nachgewiesen, dass C# für dieselbe Datenbank genau dieselben Ergebnisse liefert wie Python; die
Python-Namen in den Beschreibungen unten (`db.py`, `stats.py` …) verweisen auf diesen Ursprung.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `NovaTally.Core` | plattformneutral, unter Linux testbar: `Config` (Datenordner, `NOVATALLY_DATA`, Übernahme von „Spielzeit“), `Data/Database` (Schema, Migrationen, alle Funktionen von `db.py`), `Stats` (`stats.py`; ab 2.1 auch der Jahresrückblick in `StatsYearly.cs`, ab 2.2 der Zeitraumvergleich in `StatsCompare.cs`), `GameStatuses` (Status pro Spiel, Automatik), `Goals` (Wochenlimits und -ziele, Tray-Hinweise), `Prices` (Kosten pro Stunde), `Backup` (`backup.py`), `Demo` (`demo.py`), `LocalTime` (lokale Zeit wie Pythons `datetime`), `PyPath` (`norm_path`), `Library/GameLibrary` (`library.py`: Steam, Steam-Spielzeit, Epic, GOG, Ubisoft, GGG, installierte Programme, Spieleordner; Registry und Laufwerke austauschbar), `Library/SteamAppInfo` (Spielnamen aus dem Steam-Cache `appinfo.vdf`, binäres VDF), `Art`/`IconFetcher` (`art.py`: Cover, Symbole, eigenes PNG), `ExeIcon` (Programmsymbol, nur Windows), `Updater` (`updater.py`: Release prüfen, Prüfsumme, Ausweichweg), `Py`/`PyJson`/`PyOsPath` (Python-Verhalten: `int()`, `str()`, `round()`, `json.dumps`, `os.path`), `Tracking/Tracker` (`tracker.py`, Prozessquelle und Uhr austauschbar) und `WindowsProcessSource` (`QueryFullProcessImageName`), `Desktop/TrayText`/`TrayModel`/`TrayIconArt`/`WindowCloseLogic` (`tray.py`, `window.py`: Tooltip, Pausen-Erinnerung, Symbol, Schließen), `Desktop/RunKeyAutostart` (`autostart.py`), `FileLog` (`novatally.log`) |
| `NovaTally.Server` | der lokale Server (`server.py`): Kestrel nur auf 127.0.0.1, dieselben Routen, Statuscodes, Header und Fehlertexte; die Web-Oberfläche (`web/`) wird eingebettet. `ServerContext` mit Schnittstellen für Tracker, Prozesse, Autostart und Updates; `Instance` (Einzelinstanz, Fenster zeigen, beenden); `AppHost` (Startablauf wie `app.main`, Plattform und Tray/Fenster hinter `IAppPlatform`/`IAppShell`); `ReleaseUpdateService` (Update per Installer) |
| `NovaTally.App` | `NovaTally.exe` für Windows (`net10.0-windows`, WinForms): dünne Hülle um `AppHost` – `TrayShell` (Tray-Symbol, Menü, Hinweise), `MainWindow` (WebView2), `WindowsPlatform` (Registry, Prozesse, Starten, Browser). Baut auch unter Linux, läuft nur unter Windows |
| `NovaTally.Tests` | xUnit, läuft unter Linux und Windows. `Fixtures/schema-*.db`: Datenbanken der Schema-Stände v1.0/v1.4/v1.6/v1.7, erzeugt mit `Fixtures/make_fixtures.py` aus dem `db.py` der jeweiligen Version. `Fixtures/V211/`: der Datenbankcode von 2.1.1 (unverändert, eigener Namensraum) – damit prüfen die Tests, dass 2.1.1 eine von 2.2 geänderte Datei weiter öffnet. `ServerFixture` startet einen echten Server auf einem freien Port |
| `NovaTally.Cli` | `serve`: Server und Oberfläche ohne Tray/Fenster/Tracker (auch `--demo`, `--headless`, `--port`) – zum Entwickeln unter Linux und für `tools/ui_check.py` |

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
  beim ersten Mal mit Hinweis im Tray. Ist es 5 Minuten versteckt, gibt NovaTally WebView2 frei (spart die Edge-Prozesse
  samt Speicher); das nächste Öffnen lädt die zuletzt offene Seite neu. Beim Herunterfahren/Abmelden beendet NovaTally sich sofort und sauber. Fehlt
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
  „NovaTally“, zweiter Start zeigt es; Speicher mit offenem Fenster und nach der Freigabe von WebView2, die der Test
  per `NOVATALLY_WEBVIEW_RELEASE_SECONDS=5` beschleunigt). Der Programmordner liegt als Artefakt `NovaTally-2-app` bei jedem Lauf.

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
  Update über eine laufende v1.7.0 (Setup aus dem Release, Prüfsumme) – danach C#-Version, dieselben Sitzungen, Autostart auf `{app}\NovaTally.exe`, keine Reste.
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
  Einstellungen als JSON). NovaTally 1.x liest eine von C# geänderte Datei ohne Weiteres. Ab 2.1 kommen nur neue
  Tabellen dazu (`Database.SchemaV21`: `game_status`, `game_goals`) und neue Einstellungen (`yearly_review`,
  `last_yearly_seen`, `status_auto`, `weekly_limit_total`, `limit_notify`, `limit_notified`); die alten Tabellen
  bleiben unverändert, sodass 2.0 (und 1.x) die Datei weiter öffnet. Was 2.0 beim Zusammenführen an Status/Zielen
  liegen lässt, holt 2.1 beim Öffnen zum Ziel.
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

## Oberfläche im Browser

```bash
python3 tools/ui_check.py [--out <ordner>]    # C#-Server mit Demo-Daten in headless Chromium
```

Startet mit fester Uhrzeit (02.12.2026, `--now`), öffnet Übersicht (mit Wochen- und Jahreshinweis, Zielen und
Limits), Spieleliste, Spielseite, Sitzungen und Einstellungen, setzt auf der Spielseite ein Wochenlimit, prüft den
Statusfilter, schließt Wochenrückblick und Jahreshinweis, öffnet den Jahresrückblick, erzeugt daraus das PNG und meldet jeden JavaScript-Fehler, jede Fehlermeldung in der Konsole und jeden Fehler im Browser-Log
(z. B. CSP-Verstöße, fehlgeschlagene Anfragen). `--out` speichert Screenshots. Läuft in der CI unter Linux mit.
