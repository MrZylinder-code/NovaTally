"""Oberfläche im Browser prüfen: NovaTally (C#) mit Demo-Daten in headless Chromium.

Startet `NovaTally.Cli serve --demo --headless` auf einem freien Port mit fester Uhrzeit (02.12.2026, damit der
Jahresrückblick fällig ist), öffnet Übersicht (mit Wochen- und Jahresrückblick), Spieleliste, Spielseite, Sitzungen,
Einstellungen, den Zeitraumvergleich und den Jahresrückblick (samt PNG-Export) und meldet jeden JavaScript-Fehler, jede Fehlermeldung in der
Konsole und jeden Fehler im Browser-Log (z. B. CSP-Verstöße, fehlgeschlagene Anfragen). Optional Screenshots.

    python3 tools/ui_check.py [--out <ordner>] [--no-build]

Braucht Chromium oder Chrome (CHROMIUM setzen, falls nicht im PATH). Nur Standardbibliothek; Exit-Code 1 bei Fehlern.
"""

import argparse
import base64
import json
import os
import secrets
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CLI_PROJECT = ROOT / "dotnet" / "NovaTally.Cli" / "NovaTally.Cli.csproj"
CLI_DLL = ROOT / "dotnet" / "NovaTally.Cli" / "bin" / "Release" / "net10.0" / "NovaTally.Cli.dll"


def find_dotnet():
    for cand in (os.environ.get("DOTNET"), shutil.which("dotnet"), str(Path.home() / ".dotnet" / "dotnet")):
        if cand and Path(cand).exists():
            return cand
    sys.exit("dotnet nicht gefunden (DOTNET setzen oder SDK in ~/.dotnet installieren)")


def build_cli(dotnet):
    subprocess.run([dotnet, "build", str(CLI_PROJECT), "-c", "Release", "-m:2", "-v", "q", "-nologo"], check=True,
                   env=dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1"))


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]

PAGES = [
    # (Name, Hash, Element, das fertig geladen sein muss)
    ("uebersicht", "#/uebersicht", ".kpis"),
    ("wochenrueckblick", "#/uebersicht", "#weekly"),
    ("jahreshinweis", "#/uebersicht", "#yearly-teaser"),
    ("ziele", "#/uebersicht", "#goals-card .goal-row"),
    ("spieleliste", "#/spiele", ".tile"),
    ("spielseite", "#/spiele/{game}", "#goals-game"),
    ("sitzungen", "#/verlauf", ".sess-row"),
    ("einstellungen", "#/einstellungen", "#set-limit-notify"),
    ("vergleich", "#/vergleich", "#chart-compare svg"),
]

# Erst nach dem Schließen der Hinweise: Der Jahresrückblick merkt sich beim Ansehen das Jahr
LATER_PAGES = [
    ("jahresrueckblick", "#/jahr", "#chart-year svg"),
]

# 02.12.2026 12:00 in Berlin: Dezember → Jahresrückblick 2026 fällig
FIXED_NOW = "1796209200"


def find_chromium():
    # google-chrome zuerst: das Snap-Chromium (z. B. auf GitHub-Runnern) darf nicht in /tmp schreiben
    for cand in (os.environ.get("CHROMIUM"), "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "chrome"):
        if cand and shutil.which(cand):
            return shutil.which(cand)
    sys.exit("Chromium nicht gefunden (CHROMIUM setzen)")


class Cdp:
    """Minimaler Client für das Chrome DevTools Protocol (WebSocket ohne Zusatzpakete)."""

    def __init__(self, port):
        tabs = []
        for _ in range(100):
            try:
                tabs = json.load(urllib.request.urlopen(f"http://127.0.0.1:{port}/json", timeout=2))
                if any(t["type"] == "page" for t in tabs):
                    break
            except OSError:
                pass
            time.sleep(0.1)
        ws_url = next(t for t in tabs if t["type"] == "page")["webSocketDebuggerUrl"]
        path = ws_url.split(str(port), 1)[1]
        self.sock = socket.create_connection(("127.0.0.1", port), timeout=30)
        key = base64.b64encode(os.urandom(16)).decode()
        self.sock.sendall(f"GET {path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                          f"Sec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\n\r\n".encode())
        self.buf = b""
        while b"\r\n\r\n" not in self.buf:
            self.buf += self.sock.recv(4096)
        self.buf = self.buf.split(b"\r\n\r\n", 1)[1]
        self.id = 0
        self.problems = []

    def _send(self, obj):
        data = json.dumps(obj).encode()
        mask = os.urandom(4)
        n = len(data)
        head = bytes([0x81]) + (bytes([0x80 | n]) if n < 126 else
                                bytes([0x80 | 126]) + struct.pack(">H", n) if n < 65536 else
                                bytes([0x80 | 127]) + struct.pack(">Q", n))
        self.sock.sendall(head + mask + bytes(b ^ mask[i % 4] for i, b in enumerate(data)))

    def _exact(self, n):
        while len(self.buf) < n:
            chunk = self.sock.recv(1 << 16)
            if not chunk:
                raise ConnectionError("Chromium hat die Verbindung beendet")
            self.buf += chunk
        out, self.buf = self.buf[:n], self.buf[n:]
        return out

    def _recv(self):
        _, b2 = self._exact(2)
        n = b2 & 127
        if n == 126:
            n = struct.unpack(">H", self._exact(2))[0]
        elif n == 127:
            n = struct.unpack(">Q", self._exact(8))[0]
        return json.loads(self._exact(n))

    def _event(self, m):
        method, p = m.get("method"), m.get("params", {})
        if method == "Runtime.exceptionThrown":
            d = p["exceptionDetails"]
            self.problems.append("JS-Fehler: " + (d.get("exception", {}).get("description") or d.get("text", "")))
        elif method == "Runtime.consoleAPICalled" and p.get("type") in ("error", "assert"):
            self.problems.append("Konsole: " + " ".join(str(a.get("value", a.get("description", ""))) for a in p["args"]))
        elif method == "Log.entryAdded" and p["entry"].get("level") == "error":
            e = p["entry"]
            self.problems.append(f"Browser-Log ({e.get('source')}): {e.get('text')} {e.get('url', '')}".strip())

    def call(self, method, **params):
        self.id += 1
        self._send({"id": self.id, "method": method, "params": params})
        while True:
            m = self._recv()
            if "method" in m:
                self._event(m)
            elif m.get("id") == self.id:
                if "error" in m:
                    raise RuntimeError(f"{method}: {m['error']}")
                return m.get("result", {})

    def pump(self, seconds):
        """Ereignisse eine Weile einsammeln (Fehler, die erst nach dem Laden auftreten)."""
        end = time.time() + seconds
        self.sock.settimeout(0.1)
        try:
            while time.time() < end:
                try:
                    m = self._recv()
                except (socket.timeout, TimeoutError):
                    continue
                if "method" in m:
                    self._event(m)
        finally:
            self.sock.settimeout(30)

    def eval(self, expr):
        r = self.call("Runtime.evaluate", expression=expr, awaitPromise=True, returnByValue=True)
        if "exceptionDetails" in r:
            raise RuntimeError(f"{expr}: {r['exceptionDetails'].get('text')}")
        return r["result"].get("value")

    def wait_for(self, selector, timeout=10):
        end = time.time() + timeout
        while time.time() < end:
            if self.eval(f"!!document.querySelector({json.dumps(selector)})"):
                return True
            self.pump(0.1)
        return False

    def screenshot(self, path, selector=None):
        params = {"format": "png"}
        if selector:
            rect = self.eval(f"(() => {{ const r = document.querySelector({json.dumps(selector)}).getBoundingClientRect();"
                             " return {x: r.x + scrollX, y: r.y + scrollY, width: r.width, height: r.height}; })()")
            params.update(clip=dict(rect, scale=1), captureBeyondViewport=True)
        data = self.call("Page.captureScreenshot", **params)["data"]
        Path(path).write_bytes(base64.b64decode(data))


# Zugriffsschlüssel für diesen Lauf: Die App verlangt ihn für /api/* und /art/* (Kopfzeile oder Cookie)
TOKEN = secrets.token_hex(32)
HEADERS = {"X-NovaTally": "1", "X-NovaTally-Token": TOKEN}


def start_app(port, tmp):
    """NovaTally mit Demo-Daten starten; wartet, bis /api/ping antwortet."""
    env = dict(os.environ, TZ=os.environ.get("TZ", "Europe/Berlin"), DOTNET_CLI_TELEMETRY_OPTOUT="1",
               NOVATALLY_DATA=str(tmp / "daten"))  # eigener Datenordner: die echte Datenbank bleibt unberührt
    cmd = [find_dotnet(), str(CLI_DLL), "serve", "--demo", "--headless", "--port", str(port), "--now", FIXED_NOW,
           "--token", TOKEN]  # wie die App: Daten nur mit Zugriffsschlüssel
    proc = subprocess.Popen(cmd, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
    req = urllib.request.Request(f"http://127.0.0.1:{port}/api/ping", headers={"X-NovaTally": "1"})
    for _ in range(150):
        if proc.poll() is not None:
            sys.exit("NovaTally ist beim Start beendet:\n" + proc.stderr.read().decode(errors="replace"))
        try:
            with urllib.request.urlopen(req, timeout=1) as r:
                if json.load(r).get("app") == "NovaTally":
                    return proc
        except OSError:
            time.sleep(0.1)
    proc.kill()
    sys.exit("NovaTally antwortet nicht")


def api(port, path):
    req = urllib.request.Request(f"http://127.0.0.1:{port}/api/{path}", headers=dict(HEADERS))
    with urllib.request.urlopen(req, timeout=10) as r:
        return json.load(r)


def main():
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    p.add_argument("--out", help="Ordner für Screenshots")
    p.add_argument("--no-build", action="store_true", help="CLI nicht neu bauen")
    opts = p.parse_args()
    if not opts.no_build or not CLI_DLL.exists():
        build_cli(find_dotnet())
    out = Path(opts.out) if opts.out else None
    if out:
        out.mkdir(parents=True, exist_ok=True)
    tmp = Path(tempfile.mkdtemp(prefix="novatally-ui-"))
    app = chrome = cdp = None
    try:
        port = free_port()
        app = start_app(port, tmp)
        game = api(port, "games")[0]["id"]
        chrome = subprocess.Popen([find_chromium(), "--headless=new", "--no-sandbox", "--disable-gpu", "--no-first-run",
                                   "--disable-extensions", "--remote-debugging-port=0", "--window-size=1440,1000",
                                   f"--user-data-dir={tmp / 'chromium'}", "about:blank"],
                                  stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        port_file = tmp / "chromium" / "DevToolsActivePort"
        for _ in range(300):
            if port_file.exists() and port_file.read_text().strip():
                break
            if chrome.poll() is not None:
                sys.exit(f"Chromium ist beim Start beendet (Exit-Code {chrome.returncode}); CHROMIUM auf einen anderen Browser setzen")
            time.sleep(0.1)
        else:
            sys.exit("Chromium meldet keinen DevTools-Port (CHROMIUM auf einen anderen Browser setzen)")
        cdp = Cdp(int(port_file.read_text().split()[0]))
        for domain in ("Runtime", "Page", "Log"):
            cdp.call(f"{domain}.enable")
        base = f"http://127.0.0.1:{port}/"
        clips = {"wochenrueckblick": "#weekly", "jahreshinweis": "#yearly-teaser", "ziele": "#goals-card"}

        def visit(name, hash_, ready):
            before = len(cdp.problems)
            cdp.call("Page.navigate", url=base + hash_.format(game=game))
            ok = cdp.wait_for(ready)
            cdp.pump(1.0)  # Diagramme, Bilder, spätere Anfragen
            error_card = cdp.eval("document.querySelector('.card.empty') ? document.querySelector('.card.empty').textContent : ''")
            if not ok:
                cdp.problems.append(f"{name}: {ready} erscheint nicht")
            if "Konnte nicht geladen werden" in (error_card or ""):
                cdp.problems.append(f"{name}: {error_card.strip()}")
            title = cdp.eval("document.title")
            new = cdp.problems[before:]
            print(f"{'OK ' if not new else 'ROT'} {name:<18} {hash_.format(game=game):<16} {title}")
            for msg in new:
                print("     ", msg)
            if out:
                cdp.screenshot(out / f"{name}.png", clips.get(name) if ok else None)
            return ok

        # Zugriff: ohne Schlüssel zeigt die Seite keine Daten; der Einstieg /?t=… setzt das Cookie für alles Weitere
        # und leitet auf die Adresse ohne Schlüssel weiter
        before = len(cdp.problems)
        denied = []
        for hash_ in ("", "#/spiele", "#/verlauf", "#/vergleich", "#/jahr", "#/einstellungen"):
            cdp.call("Page.navigate", url="about:blank")
            cdp.call("Page.navigate", url=base + hash_)
            cdp.wait_for("#no-access")
            cdp.pump(1.0)  # auch danach darf keine Ansicht den Hinweis überschreiben
            denied.append(cdp.eval("(document.querySelector('#no-access') ? 'Hinweis' : 'kein Hinweis') + ' / ' + document.title"))
        if out:
            cdp.screenshot(out / "kein-zugriff.png")
        del cdp.problems[before:]  # die abgewiesenen Anfragen (403) stehen als Fehler in der Konsole – hier gewollt
        cdp.call("Page.navigate", url=base + "?t=" + TOKEN + "#/verlauf")
        entered = cdp.wait_for(".sess-row")
        href = cdp.eval("location.href")
        good = set(denied) == {"Hinweis / Kein Zugriff – NovaTally"} and entered and href == base + "#/verlauf"
        print(f"{'OK ' if good else 'ROT'} zugriff nur mit schlüssel ({href})")
        if not good:
            cdp.problems.append(f"Zugriffsschlüssel: ohne Schlüssel {denied}, nach dem Einstieg {href}, geladen: {entered}")

        for name, hash_, ready in PAGES:
            visit(name, hash_, ready)
        # Wochenrückblick schließen: merkt sich die Woche (POST weekly/seen) und verschwindet
        cdp.call("Page.navigate", url=base + "#/uebersicht")
        if cdp.wait_for("#weekly-close"):
            cdp.eval("document.querySelector('#weekly-close').click()")
            cdp.pump(1.0)
            gone = not cdp.eval("!!document.querySelector('#weekly')") and not api(port, "weekly")["due"]
            print(f"{'OK ' if gone else 'ROT'} wochenrueckblick schließen")
            if not gone:
                cdp.problems.append("Wochenrückblick lässt sich nicht schließen")
        # Wochenlimit auf der Spielseite setzen („1,5“ Stunden) und wieder entfernen
        visit("spielziele", "#/spiele/{game}", "#goal-save")
        cdp.eval("(() => { document.querySelector('#goal-limit').value = '1,5';"
                 " document.querySelector('#goal-save').click(); })()")
        cdp.pump(1.0)
        saved = api(port, f"game/{game}").get("weekly_limit")
        cdp.wait_for("#goals-game .goal-row")
        good = saved == 5400 and cdp.eval("!!document.querySelector('#goals-game .goal-row')")
        print(f"{'OK ' if good else 'ROT'} wochenlimit setzen ({saved})")
        if not good:
            cdp.problems.append(f"Wochenlimit auf der Spielseite: gespeichert {saved}, erwartet 5400")
        elif out:
            cdp.screenshot(out / "spielziele.png", "#goals-game")
        cdp.eval("(() => { document.querySelector('#goal-limit').value = '';"
                 " document.querySelector('#goal-save').click(); })()")
        cdp.pump(1.0)
        if api(port, f"game/{game}").get("weekly_limit") is not None:
            cdp.problems.append("Wochenlimit lässt sich nicht entfernen")
        # Kaufpreis auf der Spielseite setzen („19,99“), Sortierung „€/Stunde“, Preis wieder entfernen (2.2)
        before_price = api(port, f"game/{game}").get("price")
        visit("preis", "#/spiele/{game}", "#price-save")
        cdp.eval("(() => { document.querySelector('#price-input').value = '19,99';"
                 " document.querySelector('#price-save').click(); })()")
        cdp.pump(1.0)
        g = api(port, f"game/{game}")
        cdp.wait_for("#price-remove")
        shown = cdp.eval("document.querySelector('#price-card .price-val .value').textContent")
        good = g.get("price") == 19.99 and g.get("price_per_hour") is not None and "€" in (shown or "")
        print(f"{'OK ' if good else 'ROT'} kaufpreis setzen ({g.get('price')} → {shown} pro Stunde)")
        if not good:
            cdp.problems.append(f"Kaufpreis: gespeichert {g.get('price')}, angezeigt {shown!r}")
        elif out:
            cdp.screenshot(out / "preis.png", "#price-card")
        # Eingaben wie „1.000“ (Punkt als Tausendertrenner) und „59.99“ richtig lesen (2.2.1)
        parsed = cdp.eval("['1.000', '1.299', '1.234,56', '59,99', '59.99', '12.5', '1.000.000', 'abc']"
                          ".map(v => String(parseEuro(v))).join(' ')")
        expected = "1000 1299 1234.56 59.99 59.99 12.5 1000000 NaN"
        print(f"{'OK ' if parsed == expected else 'ROT'} preis-eingabe lesen ({parsed})")
        if parsed != expected:
            cdp.problems.append(f"parseEuro: {parsed!r}, erwartet {expected!r}")
        cdp.call("Page.navigate", url=base + "#/uebersicht")
        cdp.wait_for(".kpis")
        visit("preissortierung", "#/spiele", "#sort")
        cdp.eval("document.querySelector('#sort button[data-v=\"price\"]').click()")
        cdp.pump(0.5)
        names = cdp.eval("[...document.querySelectorAll('.tile .name')].map(e => e.textContent)")
        games_ = api(port, "games")
        valued = sorted((g for g in games_ if g.get("price_per_hour") is not None), key=lambda g: g["price_per_hour"])
        good = bool(valued) and names and names[0] == valued[0]["name"] and names[-1] in [g["name"] for g in games_ if g.get("price") is None]
        print(f"{'OK ' if good else 'ROT'} sortierung €/stunde ({names[0] if names else '-'} zuerst)")
        if not good:
            cdp.problems.append(f"Sortierung €/Stunde: {names[:3]} … {names[-1:] if names else ''}")
        elif out:
            cdp.screenshot(out / "preissortierung.png")
        cdp.eval("localStorage.removeItem('novatally.gamesSort'); state.gamesSort = 'time'")
        req = urllib.request.Request(f"http://127.0.0.1:{port}/api/game/{game}/price", method="POST",
                                     data=json.dumps({"price": before_price if before_price is not None else ""}).encode(),
                                     headers=dict(HEADERS, **{"Content-Type": "application/json"}))
        urllib.request.urlopen(req, timeout=10).close()
        # Zeiträume vergleichen (2.2): Voreinstellung „Monat“, dann eigene Daten
        visit("vergleich-monat", "#/verlauf", ".sess-row")
        cdp.eval("document.querySelector('a[href=\"#/vergleich\"]').click()")
        cdp.wait_for("#cmp-kind")
        cdp.eval("document.querySelector('#cmp-kind button[data-v=\"month\"]').click()")
        cdp.pump(1.0)
        txt = cdp.eval("document.querySelector('.cmp-ranges') ? document.querySelector('.cmp-ranges').textContent : ''") or ""
        good = "Dieser Monat" in txt and "Letzter Monat" in txt and cdp.eval("!!document.querySelector('#chart-compare svg')")
        print(f"{'OK ' if good else 'ROT'} vergleich monat")
        if not good:
            cdp.problems.append(f"Vergleich Monat: {txt.strip()[:120]!r}")
        elif out:
            cdp.screenshot(out / "vergleich-monat.png")
        cdp.eval("document.querySelector('#cmp-kind button[data-v=\"custom\"]').click()")
        cdp.wait_for("#cmp-go")
        cdp.eval("(() => { const set = (id, v) => { document.querySelector(id).value = v; };"
                 " set('#cmp-a-from', '2026-11-01'); set('#cmp-a-to', '2026-11-30');"
                 " set('#cmp-b-from', '2025-11-01'); set('#cmp-b-to', '2025-11-30');"
                 " document.querySelector('#cmp-go').click(); })()")
        cdp.pump(1.0)
        want = api(port, "compare?a_from=2026-11-01&a_to=2026-11-30&b_from=2025-11-01&b_to=2025-11-30")
        txt = cdp.eval("document.querySelector('.cmp-ranges') ? document.querySelector('.cmp-ranges').textContent : ''") or ""
        rows = cdp.eval("document.querySelectorAll('.cmp-table tbody tr').length")
        good = "Zeitraum A" in txt and "30 Tage" in txt and rows == len(want["games"]) and rows > 0
        print(f"{'OK ' if good else 'ROT'} vergleich eigene daten ({rows} Spiele)")
        if not good:
            cdp.problems.append(f"Vergleich eigene Daten: {rows} Zeilen, erwartet {len(want['games'])}, {txt.strip()[:120]!r}")
        elif out:
            cdp.screenshot(out / "vergleich-eigene.png")
        # Ein ungültiger gespeicherter Zeitraum (Server: 400) darf die Ansicht nicht dauerhaft blockieren
        mark = len(cdp.problems)
        cdp.eval("state.cmpCustom = {a: ['1999-01-01', '1999-01-31'], b: ['2026-11-01', '2026-11-30']}; renderCompare()")
        cdp.pump(1.5)
        # die absichtliche Antwort 400 meldet der Browser als Fehler – nur diese übergehen
        cdp.problems[mark:] = [m for m in cdp.problems[mark:] if not ("compare" in m and "400" in m)]
        good = cdp.eval("!!document.querySelector('#cmp-kind') && !!document.querySelector('#cmp-go')")
        print(f"{'OK ' if good else 'ROT'} vergleich ungültiger gespeicherter zeitraum")
        if not good:
            cdp.problems.append("Vergleich: ungültiger gespeicherter Zeitraum blockiert die Ansicht")
        cdp.eval("localStorage.removeItem('novatally.cmpKind'); localStorage.removeItem('novatally.cmpCustom'); state.cmpKind = 'week'")
        # Statusfilter in der Spieleliste: „Durchgespielt“ zeigt genau die Spiele mit diesem Status
        visit("statusfilter", "#/spiele", "#status-filter")
        cdp.eval("(() => { const s = document.querySelector('#status-filter'); s.value = 'finished';"
                 " s.dispatchEvent(new Event('change')); })()")
        cdp.pump(0.5)
        shown = cdp.eval("document.querySelectorAll('.tile').length")
        badges = cdp.eval("document.querySelectorAll('.tile .status-badge.st-finished').length")
        expected = sum(1 for g in api(port, "games") if g.get("status") == "finished")
        good = expected > 0 and shown == badges == expected
        print(f"{'OK ' if good else 'ROT'} statusfilter durchgespielt ({shown} von {expected})")
        if not good:
            cdp.problems.append(f"Statusfilter: {shown} Kacheln, {badges} Plaketten, erwartet {expected}")
        elif out:
            cdp.screenshot(out / "statusfilter.png")
        cdp.eval("localStorage.removeItem('novatally.gamesStatus'); state.gamesStatus = 'all'")
        # Spiel nur mit Steam-Zeit (2.2: legt der Steam-Import an, die Demo hat Portal 2): in der Liste und mit Spielseite
        steam_only = next((g for g in api(port, "games") if not g["seconds"] and g.get("prior")), None)
        cdp.call("Page.navigate", url=base + "#/uebersicht")  # gleiche Adresse lädt nicht neu
        cdp.wait_for(".kpis")
        visit("nur-steam", "#/spiele", ".tile")
        tiles = cdp.eval("[...document.querySelectorAll('.tile')].filter(t => t.textContent.includes('nur auf Steam')).length")
        good = steam_only is not None and tiles == 1
        print(f"{'OK ' if good else 'ROT'} spiel nur mit steam-zeit in der liste ({tiles})")
        if not good:
            cdp.problems.append(f"Spiel nur mit Steam-Zeit: API {steam_only and steam_only['name']}, Kacheln {tiles}")
        if steam_only:
            visit("nur-steam-seite", f"#/spiele/{steam_only['id']}", ".prior-card")
        # Jahreshinweis schließen: merkt sich das Jahr (POST yearly/seen)
        cdp.call("Page.navigate", url=base + "#/uebersicht")
        if cdp.wait_for("#yearly-close"):
            cdp.eval("document.querySelector('#yearly-close').click()")
            cdp.pump(1.0)
            gone = not cdp.eval("!!document.querySelector('#yearly-teaser')") and not api(port, "yearly")["due"]
            print(f"{'OK ' if gone else 'ROT'} jahreshinweis schließen")
            if not gone:
                cdp.problems.append("Jahreshinweis lässt sich nicht schließen")
        else:
            cdp.problems.append("Jahreshinweis: #yearly-close fehlt")
        for name, hash_, ready in LATER_PAGES:
            visit(name, hash_, ready)
        # Als Bild speichern: SVG → Canvas → PNG im Browser
        png = cdp.eval("yearPosterBlob(state.yearly).then(b => new Promise(ok => { const r = new FileReader();"
                       " r.onload = () => ok(b.type + '|' + r.result.split(',')[1]); r.readAsDataURL(b); }))")
        kind, _, data = (png or "").partition("|")
        raw = base64.b64decode(data) if data else b""
        good = kind == "image/png" and raw[:8] == b"\x89PNG\r\n\x1a\n" and len(raw) > 20000
        print(f"{'OK ' if good else 'ROT'} jahresrueckblick als bild ({len(raw)} Bytes)")
        if not good:
            cdp.problems.append(f"Jahresrückblick als Bild: {kind or 'kein Ergebnis'}, {len(raw)} Bytes")
        elif out:
            (out / "jahresrueckblick-bild.png").write_bytes(raw)
        cdp.pump(0.5)
    finally:
        for proc in (chrome, app):
            if proc and proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(10)
                except subprocess.TimeoutExpired:
                    proc.kill()
        shutil.rmtree(tmp, ignore_errors=True)
    failed = cdp.problems if cdp else ["Chromium nicht erreichbar"]
    for msg in failed:
        print("Fehler:", msg)
    print(f"\n{len(PAGES) + len(LATER_PAGES) + 8} Ansichten, {len(failed)} Fehler")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
