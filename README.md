# NovaTally

[![Tests](https://github.com/MrZylinder-code/NovaTally/actions/workflows/tests.yml/badge.svg)](https://github.com/MrZylinder-code/NovaTally/actions/workflows/tests.yml)

NovaTally erfasst automatisch, wie lange du welches PC-Spiel spielst, wie früher Xfire, nur ohne Chat und ohne Konto.
Die App läuft unauffällig im Infobereich (Tray) und zeigt deine Spielzeit in einer modernen Oberfläche:
pro Spiel, pro Tag, Woche, Monat und Jahr, über alle Launcher hinweg.

- **Automatisch**: erkennt Spiele aus Steam (alle Bibliotheken), Epic, GOG, Ubisoft Connect, Xbox/Game Pass,
  EA, Riot und Battle.net sowie aus eigenen Spieleordnern. Spiele ohne Launcher lassen sich mit einem Klick hinzufügen.
- **Zuverlässig**: Sitzungen unter 1 Minute werden verworfen. Laufende Sitzungen werden alle 30 Sekunden gesichert
  (bei Absturz oder Stromausfall gehen höchstens ~30 s verloren). Standby wird nicht als Spielzeit gezählt.
- **Privat**: Alles bleibt in einer SQLite-Datei unter `%APPDATA%\NovaTally`. Ins Internet geht NovaTally nur für die
  Steam-Coverbilder und – ausschließlich auf deinen Wunsch – für die Update-Suche bei GitHub.

Webseite: <https://mrzylinder-code.github.io/NovaTally/>

## Download (Windows 10/11)

Unter [Releases](https://github.com/MrZylinder-code/NovaTally/releases/latest) gibt es drei Dateien:

- **`NovaTally-Setup.exe` (empfohlen)** – ein Installations-Assistent, der
  - prüft, ob dein PC alles mitbringt (Windows 10/11, 64 Bit, WebView2 für das NovaTally-Fenster),
  - dich den Installationsordner wählen lässt (Standard: `%LOCALAPPDATA%\Programs\NovaTally`, **ohne Adminrechte**),
  - NovaTally dort als Programmordner ablegt (`NovaTally.exe`, `NovaTally.dll` und die .NET-Laufzeit),
  - Startmenü-Eintrag, auf Wunsch Desktop-Verknüpfung und Autostart anlegt,
  - fehlendes WebView2 direkt bei Microsoft nachinstalliert,
  - NovaTally unter *Einstellungen → Apps* sauber deinstallierbar macht (deine Spieldaten bleiben auf Wunsch erhalten).
- **`NovaTally-WebSetup.exe`** – derselbe Assistent, aber nur wenige MB groß: lädt beim Installieren den neuesten
  `NovaTally-Setup.exe` von GitHub (Internet nötig), prüft dessen Prüfsumme und führt ihn aus. Praktisch, wenn du
  die Datei weitergibst.
- **`NovaTally-portable.zip`** – ohne Installation: an einen festen Ort entpacken (z. B. `C:\Tools\NovaTally`) und
  `NovaTally.exe` darin starten. Die EXE braucht die Dateien daneben; verschiebe also immer den ganzen Ordner.

**Systemanforderungen:** Windows 10 oder 11, 64 Bit (x64). Sonst nichts: .NET ist enthalten (es muss nicht installiert
sein), WebView2 für das eigene Fenster ist in Windows 10/11 meist schon da. Platzbedarf etwa 150 MB.

**Von NovaTally 1.x umsteigen:** einfach den neuen `NovaTally-Setup.exe` über die vorhandene Installation
installieren, vorher nichts deinstallieren. Ordner, Autostart und Daten bleiben. Seit 2.0 ist NovaTally in C#
geschrieben statt in Python; Oberfläche, Funktionen und Daten sind dieselben.

> Windows SmartScreen warnt bei noch nicht signierten Programmen („Der Computer wurde durch Windows geschützt“).
> Dann auf „Weitere Informationen“ → „Trotzdem ausführen“ klicken. Die SHA-256-Prüfsummen stehen im Release.

## Selbst bauen

1. **.NET 10 SDK installieren** (einmalig): <https://dotnet.microsoft.com/download/dotnet/10.0> → „SDK“, Windows x64.
2. Diesen Ordner (`NovaTally`) irgendwohin auf den PC kopieren, z. B. nach `C:\Tools\NovaTally-Quellcode`.
3. **`build.bat` doppelklicken.** Das Skript baut den Programmordner `dist\NovaTally\` (dauert 1–2 Minuten). Ist
   [Inno Setup](https://jrsoftware.org/isdl.php) installiert, baut es zusätzlich `dist\NovaTally-Setup.exe`.
   Von Hand geht dasselbe mit `powershell -ExecutionPolicy Bypass -File tools\publish_app.ps1` bzw.
   `dotnet publish dotnet/NovaTally.App/NovaTally.App.csproj -c Release -r win-x64 --self-contained -o dist/NovaTally`.
4. `dist\NovaTally\NovaTally.exe` starten – oder den Installer. Den Programmordner vorher an einen festen Ort
   verschieben (immer den ganzen Ordner), denn der Autostart merkt sich diesen Pfad.

Beim ersten Start öffnet sich das Fenster, und NovaTally trägt sich in den Windows-Autostart ein
(abschaltbar unter *Einstellungen*). Danach läuft die App im Infobereich unten rechts weiter
(Symbol: blaues Quadrat mit Play-Zeichen; eventuell hinter dem Pfeil `^` versteckt).

## Bedienung

| Ansicht | Inhalt |
|---|---|
| **Übersicht** | Wochenrückblick auf die Vorwoche (einmal pro Woche), im Dezember/Januar ein Hinweis auf den Jahresrückblick, „Jetzt im Spiel“ mit Live-Timer, Heute/Woche/Monat/Gesamt, Ziele und Limits der laufenden Woche (falls eingestellt), Serien, Verlauf (7 T / 30 T / 90 T / 1 J / Gesamt), Top-Spiele, „Wann spielst du?“, Aktivitäts-Kalender |
| **Jahresrückblick** | „Dein Spielejahr“ (Knopf *Jahresrückblick* in Übersicht und Verlauf): Gesamtzeit und Vergleich zum Vorjahr, Top 5, meistgespieltes Spiel je Monat, längste Sitzung und Serie, aktivster Monat und Wochentag, neu entdeckte Spiele; frühere Jahre wählbar; *Als Bild speichern* lädt ihn als PNG herunter |
| **Spiele** | Kacheln mit Cover (Steam-Cover, sonst das Symbol der Spiel-EXE oder ein eigenes Bild) und Status-Plakette, Suche, Filter nach Status und Sortierung (Spielzeit, zuletzt gespielt, Name, €/Stunde). Ein Klick öffnet die Detailseite mit Kennzahlen, Status (Spiele ich gerade, Backlog, Pausiert, Durchgespielt mit Datum, Abgebrochen), Wochenlimit und Wochenziel, Kaufpreis und Kosten pro Stunde, Monatsverlauf und allen Sitzungen (einzeln löschbar). Nach einer Übernahme aus Steam steht dort auch die Spielzeit von vor NovaTally. Dort kannst du das Spiel auch umbenennen, ihm ein eigenes Bild geben, es mit einem anderen zusammenführen, Sitzungen bearbeiten oder nachtragen oder es ausblenden |
| **Verlauf** | Alle Sitzungen nach Tagen mit Tagessumme; jede Sitzung lässt sich bearbeiten oder löschen |
| **Zeiträume vergleichen** | Knopf im Verlauf: Woche, Monat oder Jahr bis heute gegen das gleich lange Stück davor, oder zwei frei gewählte Zeiträume. Spielzeit mit Differenz (Stunden und Prozent), Sitzungen, Spieltage, Ø pro Spieltag, Top-Spiele beider Zeiträume und Differenz je Spiel |
| **Einstellungen** | Autostart, Pause, Spiel im Tray-Symbol, Pausen-Erinnerung, Wochenrückblick, Jahresrückblick, Status automatisch anpassen, Wochenlimit für alle Spiele und Tray-Hinweis bei Limits, Design (System/Dunkel/Hell), Spiel manuell hinzufügen, eigene Spieleordner, ausgeschlossene Spiele, CSV-Export, Steam-Spielzeit von vorher, Sicherungen, Datenordner, erkannte Bibliotheken |

- **NovaTally hat ein eigenes Fenster.** Schließen (X) versteckt es nur, das Tracking läuft im Tray weiter.
  Doppelklick auf das Tray-Symbol (oder ein erneuter Start der App) holt dasselbe Fenster wieder nach vorne –
  es gibt immer nur eins.
- **Beenden**: Rechtsklick auf das Tray-Symbol → *Beenden*. Dort lässt sich das Tracking auch pausieren.
- Fährst du mit der Maus über das Tray-Symbol, zeigt es das laufende Spiel und wie lange es schon läuft.
- **Ziele und Limits** gelten pro Woche (Montag bis Sonntag). Ein Limit ist eine Obergrenze (grün, ab 80 % gelb,
  darüber rot), ein Ziel Zeit, die du dir vornimmst (Haken, sobald erreicht). Den Tray-Hinweis bei 80 % und beim
  Überschreiten schaltest du unter *Einstellungen → Ziele und Limits* ein; er kommt pro Woche und Limit nur einmal.
- **Kosten pro Stunde**: Trag auf der Spielseite den Kaufpreis ein (0 = geschenkt oder kostenlos). NovaTally teilt ihn
  durch die ganze Spielzeit des Spiels, also NovaTally- plus Steam-Zeit von vorher – bezahlt hast du einmal, egal wann
  du gespielt hast. Unter einer Stunde Spielzeit gibt es nur einen Hinweis statt eines (irreführend hohen) Werts.
- Alle Diagramme zeigen beim Darüberfahren mit der Maus die genauen Werte.

## FAQ

**Ein Spiel wird nicht erkannt.**
Starte das Spiel, öffne *Einstellungen → Spiel manuell hinzufügen → Laufende Programme anzeigen* und klicke
beim Spiel auf *Hinzufügen*. Liegen viele Spiele in einem eigenen Ordner (z. B. `D:\Spiele`), füge den Ordner
unter *Eigene Spieleordner* hinzu: Jeder Unterordner zählt dann als ein Spiel.

**Ein Programm wird fälschlich als Spiel gezählt.**
Auf der Detailseite des Spiels *Ausschließen* wählen. Es wird dann nicht mehr erfasst und taucht in keiner Statistik
mehr auf, auch rückwirkend. Unter *Einstellungen → Erkannte Bibliotheken* lassen sich Programme auch ausschließen,
bevor sie je gezählt wurden. Rückgängig geht es unter *Einstellungen → Ausgeschlossene Spiele*.
Bekannte Steam-Programme, die keine Spiele sind (Wallpaper Engine, SteamVR, OBS, Lossless Scaling …), erkennt
NovaTally von sich aus nicht als Spiel.

**Der Launcher bzw. Client eines Spiels wird mitgezählt (z. B. bei League of Legends).**
Auf der Seite des Spiels unter *Was zählt als Spielzeit?* „Nur …“ das eigentliche Spielprogramm wählen – dann zählt
nur die Zeit im Spiel. Bei League of Legends ist das schon voreingestellt: Es zählen nur die Matches.

**Werden Launcher wie Steam oder der Epic Games Launcher mitgezählt?**
Nein. Launcher, Installer, Updater, Crash-Reporter und Redistributables werden ignoriert.

**Was passiert bei Absturz, Stromausfall oder Standby?**
Laufende Sitzungen werden alle 30 Sekunden gesichert. Nach einem Absturz endet die Sitzung beim letzten
Zwischenstand. Schläft der PC, endet die Sitzung beim Einschlafen. Läuft das Spiel nach dem Aufwachen weiter,
beginnt eine neue Sitzung.

**Wo liegen meine Daten? Wie mache ich ein Backup?**
In `%APPDATA%\NovaTally\novatally.db` (in die Adressleiste des Explorers eingeben). NovaTally sichert die Datei
einmal am Tag automatisch in den Unterordner `backups` (die letzten 14 bleiben); *Einstellungen → Daten → Jetzt
sichern* sichert sofort. Zusätzlich gibt es den CSV-Export unter *Einstellungen*.

**Wie spiele ich eine Sicherung zurück?**
NovaTally über das Tray-Symbol beenden, in `%APPDATA%\NovaTally` die Dateien `novatally.db`, `novatally.db-wal`
und `novatally.db-shm` wegschieben, die gewünschte Datei aus `backups` hierher kopieren, in `novatally.db`
umbenennen und NovaTally wieder starten.

**Ein Spiel steht doppelt in der Liste.**
Das passiert z. B., wenn ein Spiel ohne Steam auf eine andere Platte umzieht. Auf der Seite des überzähligen
Eintrags *Zusammenführen …* wählen und das andere Spiel aussuchen: Alle Sitzungen wandern mit, und künftig zählt
das Spiel von beiden Orten für denselben Eintrag. Vorher legt NovaTally automatisch eine Sicherung an.

**Ich habe ohne NovaTally gespielt (oder eine Sitzung ist falsch).**
Auf der Seite des Spiels *Sitzung nachtragen* wählen. Vorhandene Sitzungen korrigierst du mit dem Stift-Symbol.

**Kann NovaTally meine Steam-Spielzeit von vorher übernehmen?**
Ja: *Einstellungen → Daten → Steam-Spielzeit von vorher → Übernehmen*. NovaTally liest dafür nur die lokale Datei
`Steam\userdata\<Konto>\config\localconfig.vdf` (bei mehreren Steam-Konten die zuletzt geänderte), ohne Internet.
Gespeichert wird je Spiel die Steam-Zeit abzüglich dessen, was NovaTally schon gezählt hat – Steam zählt ja mit –,
damit nichts doppelt zählt. Die Zeit erscheint getrennt als „vorher gespielt“ auf der Spielseite und in der
Spieleliste; Statistiken, Diagramme und Verlauf bleiben bei der Zeit aus NovaTally. Erneut übernehmen aktualisiert
die Werte, *Entfernen* löscht sie wieder. Spiele, die NovaTally noch nicht kennt (auch deinstallierte), kommen dabei
in die Spieleliste. Ihre Namen stammen aus der Steam-Bibliothek oder dem lokalen Steam-Cache
(`Steam\appcache\appinfo.vdf`); findet NovaTally keinen, heißt das Spiel vorläufig „Steam-Spiel 123“, bis ein
späteres Übernehmen den Namen kennt. Umbenennen kannst du es jederzeit, dein Name bleibt. *Entfernen* nimmt solche
Spiele wieder heraus, solange sie sonst nichts haben (keine Sitzungen, keinen Status, kein Ziel, keinen Preis).

**Das Fenster öffnet sich im Browser statt als eigenes Fenster.**
Das eigene Fenster nutzt Microsoft **WebView2**, das in Windows 10/11 bereits eingebaut ist. Fehlt es ausnahmsweise,
zeigt NovaTally die Oberfläche als Edge-Fenster ohne Adressleiste bzw. im Standardbrowser. WebView2 lässt sich bei
Microsoft kostenlos nachinstallieren („WebView2 Runtime“).

**Port 47815 ist belegt.**
NovaTally nutzt den lokalen Port 47815 (nur auf diesem PC erreichbar). Startest du die App ein zweites Mal,
öffnet sie nur das Fenster der bereits laufenden Instanz. Belegt ein anderes Programm den Port, kann NovaTally nicht
starten und meldet das.

**Mehrere Windows-Konten auf einem PC.**
Jedes Konto hat sein eigenes NovaTally mit eigenen Daten, auch wenn mehrere Personen gleichzeitig angemeldet sind
(Benutzerwechsel). Das zweite Konto weicht dabei auf den nächsten freien Port aus (47816, 47817 …). Voraussetzung:
Alle Konten nutzen Version 2.3.2 oder neuer.

**Demo ansehen, ohne echte Daten anzufassen:** `NovaTally.exe --demo` startet mit Beispieldaten in einem
eigenen Ordner (`%APPDATA%\NovaTally\demo`) – auch neben der normalen Instanz, dann mit eigenem Tray-Symbol.

**Ich hatte die Vorversion „Spielzeit“.**
NovaTally hieß früher „Spielzeit“. Beim ersten Start übernimmt NovaTally die Daten aus `%APPDATA%\Spielzeit`
automatisch (der alte Ordner bleibt als Sicherung liegen) und ersetzt den alten Autostart-Eintrag.
Die alte Version vorher über ihr Tray-Symbol beenden.

**Wie aktualisiere ich NovaTally?**
*Einstellungen → Updates → Nach Updates suchen.* Gibt es eine neue Version, zeigt NovaTally die Änderungen und
aktualisiert sich auf Klick selbst: Es lädt den neuen `NovaTally-Setup.exe` aus den GitHub-Releases, prüft seine
SHA-256-Prüfsumme und führt ihn ohne Rückfragen aus; danach startet NovaTally von selbst neu. Deine Daten und der
Autostart bleiben. Die portable Variante aktualisierst du von Hand (neues ZIP darüber entpacken); *Jetzt
aktualisieren* installiert dort stattdessen die neue Version regulär nach `%LOCALAPPDATA%\Programs\NovaTally`
(gleiche Daten; ein eingeschalteter Autostart zeigt danach auf die installierte Version).
Gesucht wird nur auf Klick; „Beim Start automatisch suchen“ ist standardmäßig aus.
Mit NovaTally 1.7.0 zeigt die Update-Suche für 2.0 den Knopf *Zum Download*: dort `NovaTally-Setup.exe` laden und
über die vorhandene Installation installieren.

**Windows meldet einen Virus (z. B. „Trojan:Win32/Bearfoos.A!ml“) – was nun?**
Das ist ein Fehlalarm. Bis 1.8.0 war NovaTally mit PyInstaller gebaut; solche Programme stuft die lernende Erkennung
des Microsoft Defender (Endung `!ml`) manchmal fälschlich als Schadsoftware ein. Seit 2.0 ist NovaTally ein normales
.NET-Programm: `NovaTally.exe` und `NovaTally.dll` plus die von Microsoft signierte .NET-Laufzeit, nichts wird beim
Start entpackt. Das macht Fehlalarme deutlich seltener; ausschließen lassen sie sich ohne eigene Code-Signatur nicht.
Passiert es trotzdem: Prüfsumme der Datei mit der im Release vergleichen, im Explorer per Rechtsklick auf den Ordner
`%LOCALAPPDATA%\Programs\NovaTally` *Mit Microsoft Defender überprüfen* wählen, die Datei bei Microsoft als
Fehlalarm melden ([Formular](https://www.microsoft.com/en-us/wdsi/filesubmission), „Incorrectly detected“) und gern
ein Issue öffnen. Der Quellcode liegt hier offen, gebaut wird ausschließlich von GitHub Actions.

**SmartScreen sagt „Der Computer wurde durch Windows geschützt“.**
SmartScreen warnt bei Programmen, die (noch) nicht digital signiert und selten heruntergeladen sind. Auf
„Weitere Informationen“ → „Trotzdem ausführen“ klicken. Wer sichergehen will, vergleicht vorher die SHA-256-Prüfsumme
(`Get-FileHash .\NovaTally-Setup.exe -Algorithm SHA256` in PowerShell) mit der im Release.

**Kann ich mehrere NovaTally.exe auf dem PC haben?**
Ja, aber es läuft immer nur eine gleichzeitig, und alle teilen dieselben Daten. Ein Update per Knopf aktualisiert die
installierte Version. Am einfachsten: nur die installierte Version behalten und andere Kopien löschen. Startest du
trotzdem eine Kopie, weist NovaTally oben darauf hin – der Autostart bleibt bei der installierten Version.

**Deinstallieren:** Mit Installer: *Windows-Einstellungen → Apps → NovaTally → Deinstallieren* – der
Deinstaller beendet NovaTally, entfernt Autostart und Verknüpfungen und fragt, ob auch die Spieldaten weg sollen.
Portable Version: In den Einstellungen den Autostart ausschalten, NovaTally beenden, den Programmordner und den
Ordner `%APPDATA%\NovaTally` löschen.

## Für Entwickler

NovaTally 2.x ist in C# (.NET 10) geschrieben; Aufbau, Start und Tests stehen in [`dotnet/README.md`](dotnet/README.md).

```
dotnet/NovaTally.Core    Daten, Statistik, Bibliotheken, Tracker, Updater (plattformneutral, unter Linux getestet)
dotnet/NovaTally.Server  lokaler Server (127.0.0.1:47815, JSON-API), Startablauf (AppHost)
dotnet/NovaTally.App     NovaTally.exe: Tray, Fenster (WebView2), Prozesse, Autostart (WinForms)
dotnet/NovaTally.Tests   Tests (xUnit, Linux und Windows)
dotnet/NovaTally.Server/web/  Oberfläche (HTML/CSS/JS, eigene SVG-Diagramme) – in die App eingebettet
installer/NovaTally.iss  Installer (Inno Setup): Systemprüfung, Ordnerwahl, Autostart, WebView2, Update über 1.x
tools/publish_app.ps1    Programmordner dist\NovaTally\ bauen; check_build.ps1 prüft ihn
tools/build_installer.ps1  Installer und Web-Installer bauen; installer_test.ps1 / websetup_test.ps1 prüfen sie
tools/release_assets.ps1 Release-Dateien, Prüfsummen, Release-Text (CI und release.yml)
```

Bauen und testen: `dotnet build dotnet/NovaTally.sln` und `dotnet test dotnet/NovaTally.sln`.
Ohne Tray/Fenster starten (auch unter Linux):
`dotnet run --project dotnet/NovaTally.Cli -- serve --demo --headless`, dann <http://127.0.0.1:47815> öffnen.

NovaTally 1.x war in Python geschrieben; dieser Code steht noch in der Git-Historie (bis Tag `v1.7.0`).

Sicherheit des lokalen Servers: Er lauscht nur auf `127.0.0.1`, prüft den `Host`-Header (Schutz gegen
DNS-Rebinding), verlangt für alle `/api/*`-Aufrufe den Header `X-NovaTally: 1` (fremde Webseiten scheitern am
CORS-Preflight) und sendet keine CORS-Header. `127.0.0.1` teilen sich alle an einem PC angemeldeten Konten: Daten
(`/api/*` außer `/api/ping`, `/art/*`) gibt es deshalb nur mit dem Zugriffsschlüssel der Instanz – als Header
`X-NovaTally-Token` oder als Cookie, das der Einstieg `/?t=<Schlüssel>` setzt. Der Schlüssel ist bei jedem Start
ein anderer; er steht mit dem Port der laufenden Instanz in `instance.json` im Datenordner, den nur das eigene
Konto lesen kann. Die Sperrdatei `novatally.lock` dort sorgt für genau eine Instanz je Konto. Der Entwickler-Server (`NovaTally.Cli serve`) verlangt
den Schlüssel nur mit `--token <Schlüssel>`.

## Mitmachen

Beiträge sind willkommen: Fehlerberichte, neue Erkennungsregeln für Launcher, Verbesserungen an der Oberfläche.
Änderungen kommen ausschließlich über **Pull Requests** in `main`. Wie das geht, steht in
[CONTRIBUTING.md](CONTRIBUTING.md). Die ursprüngliche Zielbeschreibung und der Bauplan liegen in [`docs/`](docs/).

## Lizenz

[MIT](LICENSE): frei nutzbar, veränderbar und weitergebbar, solange der Lizenzhinweis erhalten bleibt.

Die Schrift der Oberfläche und der Webseite ist [Saira](https://github.com/Omnibus-Type/Saira) von Omnibus-Type
unter der [SIL Open Font License 1.1](dotnet/NovaTally.Server/web/fonts/OFL.txt).
