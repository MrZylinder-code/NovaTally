# Änderungen

Alle nennenswerten Änderungen an NovaTally. Für jedes Release übernimmt der Release-Workflow den passenden
Abschnitt (`## <Version>`) als Beschreibung.

## 2.3.2

Mehrere Windows-Konten auf einem PC: Jede Person hat jetzt ihr eigenes NovaTally.

- **Zweites Windows-Konto (Benutzerwechsel):** Lief NovaTally schon für eine andere angemeldete Person, startete es
  für die zweite gar nicht – ihre Spielzeit wurde nicht erfasst, und beim Öffnen ging das Fenster der ersten Person
  auf. Jetzt startet für jedes Konto eine eigene Instanz mit eigenen Daten. Ist der Port 47815 schon vergeben, nimmt
  NovaTally den nächsten freien.
- **Daten bleiben beim eigenen Konto:** Die Oberfläche und ihre Schnittstelle verlangen einen Schlüssel, der im
  eigenen Datenordner liegt. Ein anderes Konto auf demselben PC kann deine Spielzeiten damit weder lesen noch ändern.
  Fenster und Tray-Symbol bringen den Schlüssel selbst mit – zu tun ist nichts. Wer die Adresse von Hand im Browser
  eintippt, sieht den Hinweis, NovaTally über das Symbol im Infobereich zu öffnen.
- **Ohne WebView2 (Oberfläche im Browser):** Der Schlüssel gilt bis zum nächsten Start von NovaTally. Ein
  Browserfenster, das von vorher offen ist, zeigt danach „Dieses Fenster hat keinen Zugriff“ – auch einmalig nach
  dem Update auf diese Version. NovaTally öffnet dann ein neues Fenster; das alte kannst du schließen.
- Ob NovaTally schon läuft, entscheidet jetzt eine Sperrdatei im Datenordner statt des Ports. `NovaTally.exe --demo`
  lässt sich deshalb neben der normalen Instanz starten.

Der Schutz gilt, sobald alle Konten auf dem PC 2.3.2 nutzen: Läuft bei jemandem noch eine ältere Version, verhält
sich NovaTally ihr gegenüber wie bisher.

## 2.3.1

Fünf Korrekturen aus einer Durchsicht des ganzen Programms.

- **Spielzeit ging verloren, wenn das Einlesen der Bibliothek lange dauerte** (etwa weil eine Platte erst aufwachen
  musste): NovaTally hielt die Pause für Standby, beendete die laufende Sitzung und begann eine neue. Die Bibliothek
  wird jetzt nebenher eingelesen, und ein fehlgeschlagener Durchlauf gilt nicht mehr als Standby.
- **Zusammengeführtes Spiel ausschließen:** In den Einstellungen stand es danach weiter als nicht ausgeschlossen, der
  Knopf blieb auf „Ausschließen“. Angezeigt wird jetzt, was für das zusammengeführte Spiel tatsächlich gilt.
- **Eigene Spieleordner:** War ein gespeicherter Ordner gerade nicht erreichbar (USB-Platte abgezogen), ließ sich die
  Liste nicht mehr ändern. Vorhanden sein muss jetzt nur noch ein Ordner, der neu dazukommt.
- **Update-Download:** Riss die Verbindung mitten im Download still ab, blieb „Lade und installiere …“ stehen, bis
  NovaTally neu gestartet wurde. Kommt 30 Sekunden lang nichts mehr an, bricht der Download jetzt mit einer Meldung ab.
- **CSV-Export:** Spielnamen, die mit `=`, `+`, `-` oder `@` beginnen, las Excel als Formel („-KLAUS-“ wurde zu
  „#NAME?“). Sie bekommen im Export einen Apostroph vorangestellt und bleiben Text.

## 2.3.0

Neues Aussehen für die ganze Oberfläche. An den Funktionen und an deinen Daten ändert sich nichts.

- **Laufende Zeit als Anzeige:** In „Jetzt im Spiel“ steht die Spielzeit groß in Signalorange. Orange ist sonst nur,
  was gerade gewählt ist oder sich anklicken lässt; Diagramme und Balken behalten ihre eigenen Farben.
- **Fenster mit Titelleiste:** Diagramme, Listen und Einstellungen haben einen Rahmen und eine Leiste mit ihrer
  Überschrift. Alle Ecken sind kantig statt rund.
- **Kennzahlen als Anzeigefelder:** Heute, Woche, Monat, Serien und die Zahlen der Spielseite teilen sich je einen
  Rahmen mit Trennlinien statt vieler einzelner Kacheln.
- **Eigene Schrift:** NovaTally bringt die Schrift Saira mit (SIL Open Font License), Zahlen stehen in ihrer schmalen
  Form. Sie liegt im Programm, es wird nichts aus dem Internet geladen.
- **Spieleliste:** Spiele ohne Bild zeigen ihren Namen groß auf einer Farbfläche statt zwei Buchstaben.
- **Farben:** Graphitgrauer Grund statt Fast-Schwarz, keine Farbverläufe und keine Schatten mehr auf den Flächen. Das
  helle Design ist entsprechend angepasst.
- **Texte:** Überschriften in normaler Schreibweise statt in Großbuchstaben, Angaben als Satz statt mit Trennpunkten,
  „im Schnitt“ statt „Ø“.
- **Jahresrückblick als Bild** im selben Aussehen, mit der neuen Schrift.
- Die Tastaturbedienung zeigt überall einen sichtbaren Fokusrahmen; wer in Windows Animationen abgeschaltet hat,
  bekommt auch hier keine.

## 2.2.1

Zwei kleine Korrekturen an den neuen Funktionen von 2.2.0.

- **Kaufpreis „1.000“** wurde als 1 € gespeichert. Ein Punkt vor genau drei Ziffern gilt jetzt als Tausendertrenner
  (1.000 → 1000 €); „59.99“ und „59,99“ bleiben 59,99 €.
- **Zeiträume vergleichen:** Ein eigener Zeitraum ging verloren, wenn NovaTally kurz nicht erreichbar war (etwa beim
  Neustart nach einem Update). Verworfen wird er jetzt nur noch, wenn NovaTally die Daten ablehnt.

## 2.2.0

Zwei neue Funktionen und eine Korrektur beim Übernehmen der Steam-Spielzeit.

- **Steam-Spielzeit von vorher: alle Spiele in der Sammlung.** Bisher war die übernommene Zeit nur bei Spielen zu
  sehen, die NovaTally schon selbst erfasst hatte. Jetzt bekommt jedes Spiel mit Steam-Zeit einen Eintrag in der
  Spieleliste, auch deinstallierte. Die Namen kommen aus der Steam-Bibliothek (installierte Spiele), sonst aus dem
  lokalen Steam-Cache (`appcache\appinfo.vdf`), alles ohne Internet. Ist dort kein Name zu finden, heißt das Spiel
  vorläufig „Steam-Spiel 123“; das nächste Übernehmen setzt den richtigen Namen, sobald er verfügbar ist. Umbenannte
  Spiele behalten deinen Namen, ausgeschlossene bleiben ausgeschlossen. *Spielzeit* sortiert jetzt nach NovaTally-
  plus Steam-Zeit. *Entfernen* nimmt auch die Spiele wieder heraus, die nur durch die Übernahme hinzukamen und sonst
  nichts haben (keine Sitzungen, kein Status, kein Ziel, kein Preis). Statistiken zählen weiter nur die Zeit aus
  NovaTally. Bitte einmal *Einstellungen → Steam-Spielzeit von vorher → Übernehmen* klicken.
- **Kosten pro Stunde**: Auf der Spielseite trägst du ein, was du für ein Spiel bezahlt hast (0 = geschenkt oder
  kostenlos). NovaTally zeigt, was dich eine Stunde Spielzeit gekostet hat: Kaufpreis geteilt durch die ganze
  Spielzeit, also NovaTally- plus Steam-Zeit von vorher. Unter einer Stunde Spielzeit steht nur ein Hinweis. Die
  Spieleliste sortiert auf Wunsch nach *€/Stunde* (günstigste zuerst, Spiele ohne Preis am Ende). Beim
  Zusammenführen bleibt der Preis des Ziels; hat es keinen, übernimmt es den des anderen Spiels.
- **Zeiträume vergleichen** (*Verlauf → Zeiträume vergleichen*): diese gegen letzte Woche, diesen gegen letzten
  Monat, dieses gegen letztes Jahr (jeweils bis heute gegen das gleich lange Stück davor) oder zwei frei gewählte
  Zeiträume. Gezeigt werden Spielzeit mit Differenz in Stunden und Prozent, Sitzungen, Spieltage, Ø pro Spieltag,
  die Top-Spiele beider Zeiträume und je Spiel die Differenz. Sitzungen an den Grenzen zählen anteilig, die laufende
  zählt mit.

Die Datenbank bekommt zwei neue Tabellen (`imported_games`, `game_prices`), die alten bleiben unverändert: NovaTally
2.1 öffnet eine von 2.2 benutzte Datei weiter. Führt 2.1 Spiele zusammen, holt 2.2 deren Preis beim nächsten Start
zum Ziel.

## 2.1.1

- **Weniger Arbeitsspeicher im Hintergrund**: Ist das NovaTally-Fenster 5 Minuten geschlossen, gibt NovaTally die
  Fensterkomponente (WebView2) frei. Ihre Edge-Prozesse belegten bisher weiter Speicher, bis NovaTally beendet wurde.
  Das Tracking läuft unverändert weiter. Beim nächsten Öffnen lädt das Fenster einen Moment neu und zeigt wieder die
  zuletzt offene Seite.

## 2.1.0

Drei Komfort-Funktionen – alle optional; ohne eigene Einstellungen verhält sich NovaTally wie 2.0.0.

- **Jahresrückblick „Dein Spielejahr“**: Gesamtzeit mit Vergleich zum Vorjahr, Top 5, das meistgespielte Spiel je
  Monat als Diagramm, längste Sitzung und Serie, aktivster Monat und Wochentag, neu entdeckte Spiele. Im Dezember
  (und im Januar für das Vorjahr) erscheint einmal ein Hinweis in der Übersicht; danach jederzeit über
  *Übersicht → Jahresrückblick* oder den Verlauf, auch für frühere Jahre. **Als Bild speichern** lädt den Rückblick
  als PNG herunter. Abschaltbar unter *Einstellungen → Allgemein*. Sitzungen über Silvester werden aufgeteilt.
- **Status pro Spiel**: Spiele ich gerade, Backlog, Pausiert, Durchgespielt (mit Datum) oder Abgebrochen – gesetzt
  auf der Spielseite, als Plakette auf der Kachel und als Filter in der Spieleliste. Startest du ein Spiel aus dem
  Backlog oder ein pausiertes, wird es automatisch zu „Spiele ich gerade“ (abschaltbar). Beim Zusammenführen bleibt
  der Status des Ziels; hat es keinen, übernimmt es den des anderen Spiels.
- **Ziele und Limits pro Woche** (Montag bis Sonntag): ein Wochenlimit für alle Spiele (*Einstellungen*), dazu
  Wochenlimit und Wochenziel pro Spiel (Spielseite). Die Übersicht zeigt den Stand als Balken – grün, ab 80 % gelb,
  über dem Limit rot; ein erreichtes Ziel bekommt einen Haken. Auf Wunsch (Standard aus) meldet das Tray-Symbol
  einmal pro Woche bei 80 % und einmal beim Überschreiten eines Limits.

Die Datenbank bekommt zwei neue Tabellen (`game_status`, `game_goals`), die alten bleiben unverändert: NovaTally
2.0.0 öffnet eine von 2.1 benutzte Datei weiter. Führt 2.0.0 Spiele zusammen, holt 2.1 deren Status und Ziele beim
nächsten Start zum Ziel. Der CSV-Export bleibt, wie er ist.

## 2.0.0

**NovaTally 2.0 ist eine Neuschreibung in C# (.NET 10).** Für dich bleibt alles wie gewohnt: gleiche Oberfläche,
gleiche Funktionen, gleiche Daten. Unter der Haube ist NovaTally jetzt ein normales Windows-Programm statt einer
mit PyInstaller gepackten Python-Anwendung:

- **Weniger Virus-Fehlalarme**: Der Microsoft Defender hat die PyInstaller-EXE teils fälschlich als Trojaner gemeldet
  („Trojan:Win32/Bearfoos.A!ml“). NovaTally 2.0 besteht aus `NovaTally.exe`, `NovaTally.dll` und der von Microsoft
  signierten .NET-Laufzeit – nichts wird mehr beim Start entpackt. Ausschließen lassen sich Fehlalarme ohne eigene
  Code-Signatur trotzdem nicht; die FAQ erklärt, was dann zu tun ist.
- **Sparsamer im Hintergrund**: Das Fenster (WebView2) lädt erst, wenn du es öffnest.
- **Nichts zusätzlich installieren**: .NET ist enthalten. Voraussetzung bleibt Windows 10 oder 11 (64 Bit).
- **Deine Daten bleiben**: `%APPDATA%\NovaTally` (Spielzeiten, Einstellungen, Sicherungen, Cover) wird ohne
  Umwandlung weiterbenutzt (gleiches Datenbankformat).

Umstieg von 1.x:

- **Einfach `NovaTally-Setup.exe` drüber installieren** – vorher nichts deinstallieren. Der Installer beendet das
  laufende NovaTally, entfernt die alten Programmdateien (Einzel-EXE bzw. Ordner `_internal`) und installiert 2.0 in
  denselben Ordner; Autostart, Startmenü-Eintrag und Daten bleiben. Wer 1.7.0 benutzt, findet unter
  *Nach Updates suchen* die neue Version mit dem Knopf *Zum Download*.
- Updates per Knopf laufen ab jetzt immer über den Installer: ohne Rückfragen, danach startet NovaTally von selbst neu.
  Bleiben beim Update Dateien einer älteren Version übrig, die es nicht mehr gibt, löscht der Installer sie.
- Die **portable Variante** ist jetzt ein ZIP (`NovaTally-portable.zip`): entpacken und `NovaTally.exe` starten.
  Die einzelne `NovaTally.exe` als Download entfällt.
- Der **Web-Installer** (`NovaTally-WebSetup.exe`) lädt den vollständigen `NovaTally-Setup.exe`, prüft dessen
  Prüfsumme und führt ihn still aus.
- Beim Deinstallieren wird auch der Zwischenspeicher des NovaTally-Fensters (`%APPDATA%\NovaTally\webview`)
  entfernt; deine Spielzeiten löscht der Deinstaller weiterhin nur auf Nachfrage.

Außerdem neu (aus der nicht veröffentlichten Version 1.8.0):

- **Tray-Symbol zeigt das laufende Spiel**: Beim Darüberfahren steht dort z. B. „NovaTally – Path of Exile
  (1 h 12 min)“, bei mehreren Spielen das längste plus „+1“. Aktualisiert sich alle 30 Sekunden; abschaltbar unter
  *Einstellungen → Allgemein*.
- **Pausen-Erinnerung** (standardmäßig aus): Nach 1, 2, 3 oder 4 Stunden am Stück erinnert eine
  Windows-Benachrichtigung an eine Pause – einmal pro Sitzung.
- **Wochenrückblick**: Zu Beginn einer Woche zeigt die Übersicht einmal die Vorwoche (Mo–So) mit Gesamtzeit,
  Spielzeit pro Tag, den drei meistgespielten Spielen und dem Vergleich zur Woche davor. Wegklicken genügt; in den
  Einstellungen abschaltbar.
- **Steam-Spielzeit von vorher übernehmen**: *Einstellungen → Daten → Steam-Spielzeit von vorher* liest die
  Spielzeit aus der lokalen Steam-Datei (`localconfig.vdf`, ohne Internet) und zeigt sie auf der Spielseite und in der
  Spieleliste als „vorher gespielt“. Was NovaTally selbst schon gezählt hat, wird abgezogen, damit nichts doppelt
  zählt. Statistiken, Diagramme und Verlauf zeigen weiterhin nur die Zeit aus NovaTally. Wiederholbar und wieder
  entfernbar.

## 1.7.0

Datenpflege:

- **Automatische Sicherung**: Einmal am Tag legt NovaTally eine Kopie der Datenbank im Ordner `backups` neben
  `novatally.db` an; die letzten 14 bleiben erhalten (je Anlass gezählt, damit viele Zusammenführungen die
  täglichen Sicherungen nicht verdrängen). *Einstellungen → Daten → Jetzt sichern* sichert sofort.
- **Spiele zusammenführen**: Steht ein Spiel doppelt in der Liste (z. B. nach dem Umzug auf eine andere Platte
  oder einer Neuinstallation), lässt es sich auf seiner Seite mit *Zusammenführen …* in das andere übernehmen.
  Alle Sitzungen wandern mit, und startest du das Spiel wieder vom alten Ort, zählt die Zeit für das gemeinsame
  Spiel. Zeiten, in denen beide gleichzeitig liefen, zählen nur einmal – auch wenn eines der beiden beim
  Zusammenführen gerade läuft. Vorher legt NovaTally automatisch eine
  Sicherung an.
- **Sitzungen bearbeiten und nachtragen**: Start und Ende jeder Sitzung lassen sich korrigieren (Stift-Symbol auf
  der Spielseite und im Verlauf), und auf der Spielseite kann man mit *Sitzung nachtragen* Spielzeit von Hand
  ergänzen – z. B. für eine Runde am Laptop. Überschneidungen mit anderen Sitzungen desselben Spiels werden
  abgelehnt. Felder, die man nicht ändert, behalten ihre sekundengenaue Zeit.
- Wählst du unter *Was zählt als Spielzeit?* ein Programm, zählt es jetzt auch dann, wenn sein Name nach einem
  Installer oder Updater klingt (z. B. „…Setup.exe“). Die Liste ignorierter Launcher-Programme vergleicht
  vollständige Dateinamen jetzt genau.
- Die Oberfläche fragt den Status sparsamer ab (wichtig bei vielen Jahren an Sitzungen).

## 1.6.1

Stabilität (Ergebnis einer Durchsicht des gesamten Codes):

- War unter *Einstellungen → Programm hinzufügen* die Prozessliste offen, konnten Spielerkennung und Liste
  gleichzeitig auf denselben Zwischenspeicher zugreifen. Dann fiel ab und zu ein Erkennungsdurchlauf aus oder die
  Liste meldete einen Fehler. Behoben.
- Die Suche nach Spiel-Symbolen im Spielordner läuft jetzt nur noch **einmal pro Spiel** – nicht mehr bei jedem
  Windows-Start (schont vor allem Festplatten). Beim nächsten Spielstart wird das Symbol trotzdem direkt aus dem
  laufenden Programm gelesen.
- Ein neu gelesenes Symbol oder eigenes Bild erscheint sofort in der Karte „Jetzt im Spiel“.

## 1.6.0

- **Logos für alle Spiele**: Spiele ohne Steam-Cover (z. B. Path of Exile direkt von Grinding Gear Games,
  League of Legends, Epic- oder Xbox-Spiele) zeigen jetzt ihr Programmsymbol statt nur Buchstaben. NovaTally liest
  es beim nächsten Spielstart aus der Spiel-EXE – für schon gespielte Spiele sucht es die EXE einmalig im
  Spielordner. Bei League of Legends wird das Symbol des Spiels genommen, nicht das des Clients.
- **Eigenes Bild pro Spiel**: Auf der Spielseite gibt es *Bild ändern* – wähle ein PNG, JPEG, WebP oder GIF
  (große Bilder werden automatisch verkleinert). *Eigenes Bild entfernen* stellt den Ausgangszustand wieder her.
  Reihenfolge: eigenes Bild → Steam-Cover → Programmsymbol → Buchstaben.
- Bilder liegen lokal im Datenordner unter `art\`; nichts wird hochgeladen.

## 1.5.0

- **Web-Installer**: Neu im Release ist `NovaTally-WebSetup.exe` – derselbe Assistent wie der normale Installer,
  aber nur wenige MB groß. Er lädt beim Installieren immer die **neueste** NovaTally von GitHub und prüft ihre
  SHA-256-Prüfsumme. Praktisch zum Weitergeben: Auch eine Monate alte Datei installiert die aktuelle Version.
- Unter *Windows-Einstellungen → Apps* steht jetzt immer die tatsächlich installierte Version – auch nach Updates
  per Button.

## 1.4.2

- **Mehrere NovaTally.exe auf dem PC**: Ist NovaTally per Setup installiert, zeigt der Autostart jetzt immer auf
  die installierte Version. Startet man zwischendurch eine andere Kopie (z. B. eine alte EXE aus „Downloads“),
  übernimmt diese den Autostart nicht mehr. Ein bereits „entführter“ Autostart wird beim nächsten Start
  automatisch auf die installierte Version zurückgestellt.
- Läuft eine Kopie statt der installierten Version, zeigt NovaTally oben einen Hinweis mit dem Button
  *Installierte Version starten*.

## 1.4.1

- **Update-Neustart repariert**: Nach „Jetzt aktualisieren“ konnte die neue Version im Fenster „Nicht gefunden“
  zeigen, begleitet von der Meldung „Failed to remove temporary directory …\_MEI…“. Ursache: Die neu gestartete
  NovaTally.exe benutzte den Temp-Ordner der alten mit, den diese beim Beenden löschte. Jetzt startet jede neue
  Instanz eigenständig. Wird 1.4.1 noch von einer älteren Version gestartet, startet sie sich einmal selbst sauber
  neu (die Temp-Meldung der alten Version kann dabei ein letztes Mal erscheinen).

## 1.4.0

- **Nur die Zeit im Spiel zählen**: Auf der Seite jedes Spiels gibt es jetzt „Was zählt als Spielzeit?“ – entweder
  alle Programme im Spielordner (wie bisher) oder **nur das eigentliche Spielprogramm**. Zur Auswahl stehen die
  Programme, die NovaTally bei diesem Spiel schon gesehen hat; andere lassen sich per Dateiname eintragen.
- **League of Legends** zählt ab jetzt von Haus aus nur die **Matches** (`League of Legends.exe`) – Client, Lobby,
  Warteschlange und Champion-Auswahl nicht mehr. Jedes Match ist eine eigene Sitzung. Bereits erfasste
  LoL-Zeiten bleiben unverändert (sie lassen sich nachträglich nicht aufteilen).

## 1.3.1

- **Herunterfahren wird nicht mehr aufgehalten**: Das NovaTally-Fenster brach beim Herunterfahren bzw. Abmelden
  das Schließen ab (eigentlich gedacht als „Schließen = im Infobereich weiterlaufen“). Windows konnte dann
  „NovaTally verhindert das Herunterfahren“ melden. Jetzt beendet sich NovaTally dabei sauber.
- **Laufwerke**: Für die Spielerkennung werden nur noch feste lokale Laufwerke angesehen – keine Netzlaufwerke,
  DVD-Laufwerke oder Kartenleser. Das vermeidet Hänger bei getrennten Netzlaufwerken und Meldungen wie
  „Kein Datenträger im Laufwerk“; solche Systemfehler-Dialoge sind zusätzlich abgeschaltet.
- Im Hintergrund (Fenster versteckt) fragt die Oberfläche nicht mehr alle 5 Sekunden den Status ab.
- Heruntergeladene Installer früherer Updates werden aus dem Temp-Ordner entfernt.

## 1.3.0

- **Installer**: Neu gibt es `NovaTally-Setup.exe`. Der Assistent prüft die Voraussetzungen (Windows 10/11,
  64 Bit, WebView2), lässt dich den Ordner wählen (Standard ohne Adminrechte unter
  `%LOCALAPPDATA%\Programs\NovaTally`), legt Startmenü-Eintrag, auf Wunsch Desktop-Verknüpfung und Autostart an
  und installiert fehlendes WebView2 bei Microsoft nach.
- **Sauber deinstallieren** über *Windows-Einstellungen → Apps*: Autostart und Verknüpfungen werden entfernt, auf
  Wunsch auch die Spieldaten (Standard: behalten).
- Installer und Deinstaller beenden ein laufendes NovaTally vorher sauber – die laufende Sitzung wird gespeichert.
- **Update-Button** für geschützte Ordner (z. B. `C:\Program Files`): lädt dort den neuen Installer, prüft
  ihn und startet ihn.
- Die portable `NovaTally.exe` gibt es weiterhin.

## 1.2.0

- **Eigenes Fenster**: NovaTally öffnet sich jetzt in einem eigenen Programmfenster (Microsoft WebView2, in
  Windows 10/11 eingebaut) statt als Edge-Fenster – mit eigenem Eintrag in der Taskleiste und ohne Edge im
  Hintergrund. Die Oberfläche bleibt gleich.
- Es gibt immer genau **ein** Fenster: Schließen (X) versteckt es nur, ein Tray-Klick oder ein zweiter Start holt
  es zurück. Beim ersten Verstecken erklärt ein kurzer Hinweis, dass NovaTally im Infobereich weiterzählt.
- Fehlt WebView2 ausnahmsweise, öffnet sich die Oberfläche wie bisher über Edge bzw. den Browser.

## 1.1.1

- **Update-Suche repariert**: In der Windows-EXE meldete sie „GitHub ist gerade nicht erreichbar“. NovaTally bringt
  jetzt die nötigen Sicherheitszertifikate selbst mit, nutzt notfalls einen Ausweichweg über die Release-Seite und
  nennt bei Problemen den genauen Grund (z. B. Zertifikat, Zeitüberschreitung, keine Internetverbindung).
- **Kein doppeltes Fenster mehr**: Ein Klick aufs Tray-Symbol (oder ein zweiter Start) holt ein bereits offenes
  NovaTally-Fenster nach vorne, statt ein weiteres zu öffnen.

## 1.1.0

- **Update-Button**: *Einstellungen → Updates → Nach Updates suchen* zeigt neue Versionen samt Änderungen.
  Ein Klick auf *Jetzt aktualisieren* lädt die neue `NovaTally.exe` aus den GitHub-Releases, prüft die
  SHA-256-Prüfsumme, ersetzt die alte Datei und startet NovaTally neu – Daten und Autostart bleiben.
- Läuft NovaTally aus einem Git-Ordner, holt der Button den neuen Stand per `git pull`.
- Gesucht wird nur auf Klick. Optional lässt sich die Suche beim Start einschalten (standardmäßig aus);
  ein gefundenes Update wird dann in der Seitenleiste angezeigt.

## 1.0.1

- **Mehr Spiele werden automatisch erkannt**: NovaTally liest jetzt auch die Windows-Liste der installierten
  Programme und erkennt darin Spiele bekannter Hersteller – z. B. **Path of Exile** (Standalone-Client von
  Grinding Gear Games), Spiele aus der **EA app**, von Blizzard/Activision, Riot, Rockstar, CD Projekt,
  Wargaming, Gaijin, Digital Extremes, HoYoverse, Kuro Games, Square Enix, Jagex u. a.
- Path of Exile 1 und 2 werden zusätzlich über den Ordner `Grinding Gear Games` und den Registry-Eintrag erkannt.
- Launcher, Anti-Cheat-Dienste (z. B. Riot Vanguard, BattlEye) und Werkzeuge werden dabei sicher ausgeschlossen,
  damit nichts dauerhaft als Spielzeit zählt.
- Bereits manuell hinzugefügte Spiele bleiben unverändert und haben weiter Vorrang.
- **Programme ausschließen**: „Ausblenden“ heißt jetzt „Ausschließen“. Neu: In *Einstellungen → Erkannte
  Bibliotheken* hat jedes erkannte Spiel einen Button *Ausschließen* – auch bevor es je gezählt wurde.
- **Keine Spiele**: Bekannte Steam-Programme wie **Wallpaper Engine**, SteamVR, OBS Studio, Lossless Scaling,
  Soundpad oder Blender werden nicht mehr als Spiel erkannt. Wurden sie bereits erfasst, schließt NovaTally sie
  beim ersten Start einmalig aus (unter *Ausgeschlossene Spiele* rückgängig zu machen).

## 1.0.0

Erste Version von NovaTally.

- **Automatisches Tracking im Hintergrund**: läuft im Infobereich, startet mit Windows (abschaltbar),
  zählt mehrere Prozesse eines Spiels als eine Sitzung und verwirft Sitzungen unter 1 Minute.
- **Absturz- und standby-sicher**: laufende Sitzungen werden alle 30 Sekunden gesichert,
  Schlafzeit zählt nicht als Spielzeit. Tracking lässt sich pausieren.
- **Spielerkennung ohne Pflege**: Steam (alle Bibliotheken), Epic, GOG, Ubisoft Connect, Xbox/Game Pass,
  EA, Riot, Battle.net, eigene Spieleordner und manuell hinzugefügte Programme.
- **Statistik-Oberfläche**: Übersicht mit „Jetzt im Spiel“, Kennzahlen, Serien, Verlauf (7 Tage bis Gesamt),
  Top-Spielen, Tageszeiten und Aktivitäts-Kalender; Spieleseite mit Steam-Covern; Verlauf; Einstellungen.
  Dunkles und helles Design.
- **Deine Daten bleiben lokal**: SQLite unter `%APPDATA%\NovaTally`, kein Konto, keine Cloud, CSV-Export.
- Übernimmt Daten der Vorversion „Spielzeit“ automatisch.
