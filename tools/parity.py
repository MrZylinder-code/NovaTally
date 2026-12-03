"""Parität NovaTally 2.0 (C#) ↔ 1.x (Python): dieselbe Datenbank, dieselbe feste Uhrzeit, dasselbe JSON?

Vergleicht für jede Szene die Auswertungen von novatally.stats/backup/db mit denen von dotnet/NovaTally.Cli:
overview (alle Zeiträume), games_list, game_detail (jedes Spiel), sessions_list, status_running, weekly_review,
weekly_due, Farbplätze, Sicherungen, vorher gespielt, Einstellungen.

Szenen (je feste Uhrzeit):
  python-demo   Demo-DB von Python (seed=42) + laufende Sitzung
  cs-edit       dieselbe DB, danach von C# bearbeitet (zusammenführen, nachtragen, ausblenden …) – Python liest sie
  cs-demo       Demo-DB von C# – Python liest sie
  schema-vX     Test-DB im Schema einer alten Version, von C# ergänzt – Python liest sie
  http-get      Python-Server (tools/parity_server.py) und C#-Server (NovaTally.Cli serve) auf Kopien derselben
                Demo-DB mit fester Uhrzeit: jede GET-Route (Statuscode, Header, JSON bzw. Bytes)
  library       Bibliotheks-Parser (VDF, ACF, libraryfolders, Steam, Steam-Spielzeit, Epic, Unterordner, installierte
                Programme, Gesamtscan, Zusammenfassung) auf dieselben Beispieldateien: `NovaTally.Cli library` gegen
                novatally/library.py
  tracker       dieselbe Folge von Prozess-Schnappschüssen, Zeitpunkten und Aktionen (Pause, Ausblenden, Zusammenführen,
                manuelles Spiel, „nur dieses Programm“ …) an novatally.tracker.Tracker und am C#-Tracker
                (`NovaTally.Cli tracker`); verglichen werden danach alle Tabellen beider Datenbanken
  http-post     dieselbe Folge von POST-Aufrufen (gültige und ungültige Eingaben) gegen beide Server; verglichen
                werden die Antworten und danach der Inhalt beider Datenbanken, Sicherungen und Bilder

Zeitzone fest Europe/Berlin (Sommerzeitwechsel in den Daten). Aufruf (baut das CLI, falls nötig):

    python3 tools/parity.py [--keep]
"""

import argparse
import hashlib
import http.client
import http.server
import json
import os
import shutil
import socket
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time
from datetime import datetime
from pathlib import Path

os.environ["TZ"] = "Europe/Berlin"
time.tzset()

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from novatally import backup, demo, library, stats  # noqa: E402
from novatally.db import Database  # noqa: E402

CLI_PROJECT = ROOT / "dotnet" / "NovaTally.Cli" / "NovaTally.Cli.csproj"
CLI_DLL = ROOT / "dotnet" / "NovaTally.Cli" / "bin" / "Release" / "net10.0" / "NovaTally.Cli.dll"
FIXTURES = ROOT / "dotnet" / "NovaTally.Tests" / "Fixtures"
# Feste Zeitpunkte: kurz nach dem Sommerzeitbeginn 2026 (Sonntag/Montag) und kurz nach dem Sommerzeitende
NOWS = [
    int(datetime(2026, 3, 30, 21, 15).timestamp()),
    int(datetime(2026, 10, 26, 7, 30).timestamp()),
    int(datetime(2026, 12, 2, 12, 0).timestamp()),
]
# Gleitkomma: Alle Werte sind Summen ganzer Sekunden (Sitzungsgrenzen und Mitternacht sind ganzzahlig), also exakt.
# Die Toleranz fängt nur Rundungsreste ab, falls einmal mit gebrochener Uhrzeit verglichen wird.
TOLERANCE = 1e-6


def find_dotnet():
    for cand in (os.environ.get("DOTNET"), shutil.which("dotnet"), str(Path.home() / ".dotnet" / "dotnet")):
        if cand and Path(cand).exists():
            return cand
    sys.exit("dotnet nicht gefunden (DOTNET setzen oder SDK in ~/.dotnet installieren)")


def build_cli(dotnet):
    subprocess.run([dotnet, "build", str(CLI_PROJECT), "-c", "Release", "-m:2", "-v", "q", "-nologo"], check=True,
                   env=dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1"))


def cs(dotnet, *args):
    out = subprocess.run([dotnet, str(CLI_DLL), *map(str, args)], check=True, capture_output=True, text=True)
    return out.stdout


def py_dump(path, now):
    """Dasselbe wie `NovaTally.Cli dump`, mit dem Python-Code von NovaTally 1.x."""
    db = Database(path)
    try:
        ids = [r["id"] for r in db._all("SELECT id FROM games ORDER BY id")]
        ids.append(max(ids) + 1 if ids else 1)
        running, last = stats.status_running(db, now)
        review = stats.weekly_review(db, now)
        result = {
            "overview": {r: stats.overview(db, r, now=now) for r in ("7", "30", "90", "365", "all", "unsinn")},
            "games_list": stats.games_list(db, now),
            "game_detail": {str(i): stats.game_detail(db, i, now) for i in ids},
            "sessions_list": stats.sessions_list(db, 300, now),
            "sessions_list_5": stats.sessions_list(db, 5, now),
            "status_running": {"running": running, "last": last},
            "weekly_review": review,
            "weekly_due": {
                "nie": stats.weekly_due(review, None),
                "diese": stats.weekly_due(review, review["week"]),
                "alt": stats.weekly_due(review, "2000-01-01"),
                "aus": stats.weekly_due(review, None, enabled=False),
            },
            "color_slots_db": {str(k): v for k, v in stats.color_slots_db(db).items()},
            "backups": [{"name": b["name"], "time": round(b["time"]), "size": b["size"], "reason": b["reason"]}
                        for b in backup.list_backups(db)],
            "backup_due": [backup.due(db, now), backup.due(db, now + 86400)],
            "prior_info": db.prior_info("steam"),
            "settings": {k: db.get_setting(k) for k in ("theme", "auto_excluded", "only_exe_defaults")},
        }
    finally:
        db.close()
    return json.loads(json.dumps(result))


def compare(a, b, path, diffs):
    """Rekursiv vergleichen; Zahlen numerisch (int/float egal), bool ist keine Zahl."""
    if isinstance(a, bool) or isinstance(b, bool):
        if a is not b:
            diffs.append(f"{path}: Python {a!r} ≠ C# {b!r}")
    elif isinstance(a, (int, float)) and isinstance(b, (int, float)):
        if isinstance(a, int) and isinstance(b, int):
            if a != b:
                diffs.append(f"{path}: Python {a!r} ≠ C# {b!r}")
        elif abs(a - b) > TOLERANCE:
            diffs.append(f"{path}: Python {a!r} ≠ C# {b!r}")
    elif isinstance(a, dict) and isinstance(b, dict):
        for k in sorted(set(a) | set(b)):
            if k not in a or k not in b:
                diffs.append(f"{path}.{k}: nur in {'Python' if k in a else 'C#'}")
            else:
                compare(a[k], b[k], f"{path}.{k}", diffs)
    elif isinstance(a, list) and isinstance(b, list):
        if len(a) != len(b):
            diffs.append(f"{path}: Länge Python {len(a)} ≠ C# {len(b)}")
        for i, (x, y) in enumerate(zip(a, b)):
            compare(x, y, f"{path}[{i}]", diffs)
    elif a != b:
        diffs.append(f"{path}: Python {a!r} ≠ C# {b!r}")


def count_values(x):
    if isinstance(x, dict):
        return sum(count_values(v) for v in x.values())
    if isinstance(x, list):
        return sum(count_values(v) for v in x)
    return 1


def check(dotnet, name, path, now, report):
    expected = py_dump(path, now)
    actual = json.loads(cs(dotnet, "dump", path, "--now", now))
    diffs = []
    compare(expected, actual, "", diffs)
    report.append((name, now, count_values(expected), diffs))
    return diffs


# ------------------------------------------------------------------ HTTP: beide Server
PY_SERVER = ROOT / "tools" / "parity_server.py"
# Header, die beide Server gleich setzen müssen
HEADERS = ("Content-Type", "Cache-Control", "X-Content-Type-Options", "Referrer-Policy", "Content-Security-Policy",
           "Content-Disposition", "Cross-Origin-Resource-Policy", "Access-Control-Allow-Origin")


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class Release(http.server.BaseHTTPRequestHandler):
    """Ersatz für die GitHub-API (kein Netz im Vergleich)."""
    body = b"{}"

    def do_GET(self):  # noqa: N802
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(self.body)))
        self.end_headers()
        self.wfile.write(self.body)

    def log_message(self, *args):
        pass


def fake_release():
    prefix = "https://github.com/MrZylinder-code/NovaTally/releases/download/v9.9.9/"
    Release.body = json.dumps({
        "tag_name": "v9.9.9", "html_url": "https://github.com/MrZylinder-code/NovaTally/releases/tag/v9.9.9",
        "body": "- Neue Funktion\r\n- Fehler behoben\r\n\r\n### Installation\r\n1. Herunterladen",
        "assets": [{"name": n, "browser_download_url": prefix + n} for n in
                   ("NovaTally.exe", "NovaTally.exe.sha256", "NovaTally-Setup.exe", "NovaTally-Setup.exe.sha256")],
    }).encode()
    srv = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Release)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    return srv, f"http://127.0.0.1:{srv.server_address[1]}/latest"


class Server:
    """Ein laufender NovaTally-Server (Python oder C#) mit eigenem Datenordner."""

    def __init__(self, name, cmd, data, port):
        self.name, self.data, self.port = name, Path(data), port
        env = dict(os.environ, NOVATALLY_DATA=str(data), TZ="Europe/Berlin", DOTNET_CLI_TELEMETRY_OPTOUT="1")
        self.log = open(Path(data).parent / f"{name}.log", "w")
        self.proc = subprocess.Popen(cmd, env=env, stdout=self.log, stderr=subprocess.STDOUT)
        deadline = time.time() + 60
        while time.time() < deadline:
            if self.proc.poll() is not None:
                raise RuntimeError(f"{name}-Server beendet sich sofort, siehe {self.log.name}")
            try:
                if self.request("GET", "/api/ping")[0] == 200:
                    return
            except OSError:
                pass
            time.sleep(0.1)
        raise RuntimeError(f"{name}-Server antwortet nicht")

    def request(self, method, path, body=None, headers=None, api=True):
        h = {"Host": f"127.0.0.1:{self.port}"}
        if api:
            h["X-NovaTally"] = "1"
        if body is not None and not isinstance(body, bytes):
            body = json.dumps(body).encode()
            h["Content-Type"] = "application/json"
        h.update({k: v.replace("{port}", str(self.port)) for k, v in (headers or {}).items()})
        con = http.client.HTTPConnection("127.0.0.1", self.port, timeout=30)
        try:
            con.putrequest(method, path, skip_host=True, skip_accept_encoding=True)
            for k, v in h.items():
                con.putheader(k, v)
            if body is not None:
                con.putheader("Content-Length", str(len(body)))
            con.endheaders(body)
            r = con.getresponse()
            headers = {k: r.getheader(k) for k in HEADERS + ("Content-Length",)}
            return r.status, headers, r.read()
        finally:
            con.close()

    def stop(self):
        try:
            self.request("POST", "/api/quit", {})
        except OSError:
            pass
        try:
            self.proc.wait(20)
        except subprocess.TimeoutExpired:
            self.proc.kill()
        self.log.close()


def start_servers(dotnet, tmp, now, db_file, demo, release_url, steam=None, prepare=None):
    """Kopien derselben Datenbank, je ein Python- und ein C#-Server mit fester Uhrzeit."""
    servers = []
    for name in ("py", "cs"):
        data = tmp / f"{name}-data"
        folder = data / "demo" if demo else data
        folder.mkdir(parents=True)
        shutil.copy(db_file, folder / "novatally.db")
        if prepare:
            prepare(folder)
        port = free_port()
        extra = (["--demo"] if demo else []) + ["--now", str(now), "--release-api", release_url] + \
                (["--steam", str(steam)] if steam else [])
        if name == "py":
            cmd = [sys.executable, str(PY_SERVER), "--data", str(data), "--port", str(port)] + extra
        else:
            cmd = [dotnet, str(CLI_DLL), "serve", "--headless", "--port", str(port)] + extra
        servers.append(Server(name, cmd, data, port))
    return servers


def normalize(value, server):
    """Pfade des eigenen Datenordners vereinheitlichen (jeder Server hat seine Kopie)."""
    if isinstance(value, str):
        return value.replace(str(server.data), "<DATA>")
    if isinstance(value, list):
        return [normalize(v, server) for v in value]
    if isinstance(value, dict):
        return {k: normalize(v, server) for k, v in value.items()}
    return value


def compare_response(label, py, cs, py_srv, cs_srv, diffs):
    (ps, ph, pb), (cs_status, ch, cb) = py, cs
    if ps != cs_status:
        diffs.append(f"{label}: Status Python {ps} ≠ C# {cs_status}")
    for k in HEADERS:
        if ph.get(k) != ch.get(k):
            diffs.append(f"{label}: Header {k} Python {ph.get(k)!r} ≠ C# {ch.get(k)!r}")
    if "json" in (ph.get("Content-Type") or "") and (pb or cb):
        try:
            a, b = normalize(json.loads(pb), py_srv), normalize(json.loads(cb), cs_srv)
        except ValueError as e:
            diffs.append(f"{label}: kein JSON ({e})")
            return 1
        compare(a, b, label, diffs)
        return count_values(a)
    if ph.get("Content-Length") != ch.get("Content-Length") and "json" not in (ph.get("Content-Type") or ""):
        diffs.append(f"{label}: Content-Length Python {ph.get('Content-Length')} ≠ C# {ch.get('Content-Length')}")
    if pb != cb:
        diffs.append(f"{label}: Inhalt Python {len(pb)} Bytes ({hashlib.sha256(pb).hexdigest()[:12]}) ≠ "
                     f"C# {len(cb)} Bytes ({hashlib.sha256(cb).hexdigest()[:12]})")
    return 1


def png_1x1():
    from novatally import art
    return art.png_encode(2, 2, bytes([10, 20, 30, 255]) * 4)


def http_get_scene(dotnet, tmp, now, report):
    """Jede GET-Route beider Server auf Kopien derselben Demo-DB (feste Uhrzeit, gleiche Bilder)."""
    src = tmp / "http-get-src.db"
    db = Database(src)
    demo.fill(db, now=now, seed=42)
    demo.start_running(db, now=now)
    games = [g["id"] for g in db._all("SELECT id FROM games ORDER BY id")]
    db.set_art_version(games[0], "icon_v", 1700000000)
    db.set_art_version(games[1], "cover_v", 1700000000123)
    db.set_art_version(games[2], "cover_v", 1700000000124)  # kaputtes Bild → 404
    db.close()

    def art_files(folder):
        art_dir = folder / "art"
        art_dir.mkdir()
        (art_dir / f"icon_{games[0]}.png").write_bytes(png_1x1())
        (art_dir / f"cover_{games[1]}").write_bytes(b"\xff\xd8\xff\xe0" + b"JPEG" * 50)
        (art_dir / f"cover_{games[2]}").write_bytes(b"kein Bild")

    rel, rel_url = fake_release()
    (tmp / "http-get").mkdir()
    py = cs = None
    diffs, n = [], 0
    try:
        py, cs = start_servers(dotnet, tmp / "http-get", now, src, True, rel_url, prepare=art_files)
        paths = ["/", "/index.html", "/app.css", "/app.js", "/icon.ico", "/favicon.ico", "/nicht-da", "/app.js?v=1",
                 "/APP.JS", "/../novatally/db.py", "/%2e%2e/novatally/db.py", "/app.css;x",
                 "/api/ping", "/api/status", "/api/overview",
                 *[f"/api/overview?range={r}" for r in ("7", "30", "90", "365", "all", "quatsch", "", "%207%20", "+7", "%2B30",
                                                       "9_0", "-7", "7&range=30")],
                 "/api/overview?range", "/api/games", "/api/weekly",
                 *[f"/api/game/{g}" for g in games], "/api/game/0", "/api/game/999999", "/api/game/007",
                 "/api/game/99999999999999999999999", "/api/game/abc", "/api/game/1/", "/api/game/%31",
                 "/api/sessions", *[f"/api/sessions?limit={x}" for x in ("5", "0", "-3", "abc", "99999999", "1_0", "%205")],
                 "/api/processes", "/api/settings", "/api/export.csv", "/api/unbekannt", "/API/PING", "/api/",
                 *[f"/art/{g}/{k}" for g in games[:3] for k in ("icon", "cover")], "/art/999/icon", "/art/x/icon",
                 f"/art/{games[0]}/other", f"/art/{games[0]}/icon?v=1", "/art/",
                 "/api/update/check", "/api/status", "/api/settings"]
        cases = [("GET", p, {}, True) for p in paths]
        cases += [
            ("GET", "/api/ping", {}, False),                                     # ohne X-NovaTally
            ("GET", "/api/ping", {"X-NovaTally": "2"}, True),
            ("GET", "/api/ping", {"Host": "boese.example:{port}"}, True),        # DNS-Rebinding
            ("GET", "/", {"Host": "novatally.example:{port}"}, False),
            ("GET", "/api/ping", {"Host": "LOCALHOST:{port}"}, True),
            ("GET", "/", {"Host": " localhost:{port} "}, False),
            ("GET", "/api/ping", {"Host": "127.0.0.1"}, True),
            ("GET", "/art/1/icon", {}, False),                                   # Bilder ohne Pflicht-Header
            ("HEAD", "/", {}, False),
            ("HEAD", "/api/status", {}, True),
        ]
        for method, path, headers, api in cases:
            label = f"{method} {path}" + (f" {headers}" if headers else "") + ("" if api else " (ohne Header)")
            a = py.request(method, path, headers=headers, api=api)
            b = cs.request(method, path, headers=headers, api=api)
            n += compare_response(label, a, b, py, cs, diffs)
    finally:
        for srv in (py, cs):
            if srv:
                srv.stop()
        rel.shutdown()
    report.append(("http-get", now, n, diffs))
    return len(cases)


def dump_tables(path):
    """Alle Tabellen einer Datenbank als Zeilenlisten (für den Vergleich nach den POST-Aufrufen)."""
    con = sqlite3.connect(path)
    try:
        tables = [r[0] for r in con.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name")]
        return {t: [list(r) for r in con.execute(f'SELECT * FROM "{t}" ORDER BY rowid')] for t in tables}
    finally:
        con.close()


def folder_files(folder):
    """{Dateiname: SHA-256} eines Ordners (fehlt er: leer)."""
    if not folder.is_dir():
        return {}
    return {f.name: hashlib.sha256(f.read_bytes()).hexdigest() for f in sorted(folder.iterdir())}


LOCALCONFIG = (
    '"UserLocalConfigStore"\n{\n "Software" { "Valve" { "Steam" {\n  "apps"\n  {\n'
    '   "730" { "LastPlayed" "1700000000" "Playtime" "600" "cloud" { "quota" "1" } }\n'
    '   "440" { "playtime" "30" }\n   "228980" { "Playtime" "999" }\n   "20" { "Playtime" "0" }\n'
    '   "1086940" { "Playtime" " +1_200 " }\n   "x1" { "Playtime" "5" }\n  }\n } } }\n}\n')


def post_cases(games, sessions, folder, now):
    """Folge von POST-Aufrufen wie aus der Oberfläche – dazu ungültige Eingaben (fehlende Felder, falsche Typen)."""
    g0, g1, g2, g3, g4 = games[:5]
    s_closed = sessions
    end = int(now) - 10 * 86400
    old = int(now) - 700 * 86400
    png = png_1x1()
    c = []

    def post(path, body=None, raw=None, api=True):
        c.append(("POST", path, raw if raw is not None else (body if body is not None else {}), api))

    def get(path):
        c.append(("GET", path, None, True))

    # Umbenennen und Ausschließen
    for name in ("CS2", "  ", "x" * 201, "x" * 200, 123, 1.5, True, [1, "a"], {"a": None}, 0, None, "Ünïcødé 🎮 ", "\x1f Name \x1c"):
        post(f"/api/game/{g0}/rename", {"name": name})
    post(f"/api/game/{g0}/rename", raw=b'{"name": 1e16}')
    post(f"/api/game/{g0}/rename", raw=b'{"name": 12345678901234567890123}')
    post(f"/api/game/{g0}/rename", {})
    post("/api/game/999999/rename", {"name": "x"})
    post("/api/game/99999999999999999999999/rename", {"name": "x"})
    for ignored in (True, "nein", [], {}, None, 0.0, False):
        post(f"/api/game/{g1}/ignore", {"ignored": ignored})
    post(f"/api/game/{g1}/ignore", {})
    post(f"/api/game/{g1}/ignore", {"ignored": False})
    # Welches Programm zählt
    for exe in ("Game.exe", ' "Spiel.EXE" ', "C:\\x\\game.exe", "a/b.exe", "", "  ", None, 5, True, "x" * 261, "ß.exe", "x" * 260):
        post(f"/api/game/{g2}/only_exe", {"exe": exe})
    post(f"/api/game/{g2}/only_exe", {})
    post("/api/game/999999/only_exe", {"exe": "x.exe"})
    # Eigenes Bild
    post(f"/api/game/{g3}/cover", raw=png)
    get(f"/art/{g3}/cover")
    post(f"/api/game/{g3}/cover", raw=b"<svg onload=alert(1)>")
    post(f"/api/game/{g3}/cover", raw=b"")
    post("/api/game/999999/cover", raw=png)
    post(f"/api/game/{g4}/cover", raw=b"GIF89a" + b"\0" * 20)
    post(f"/api/game/{g4}/cover/remove")
    post(f"/api/game/{g4}/cover/remove")
    post("/api/game/999999/cover/remove")
    get(f"/art/{g4}/cover")
    # Sitzungen nachtragen, bearbeiten, löschen
    post("/api/session/add", {"game_id": g0, "start": old - 3600, "end": old})
    post("/api/session/add", {"game_id": g0, "start": old - 600, "end": old + 60})  # Überschneidung
    post("/api/session/add", {"game_id": str(g1), "start": old - 3600, "end": old})
    post("/api/session/add", {"game_id": f" {g2} ", "start": old - 3600.7, "end": old + 0.9})
    post("/api/session/add", {"game_id": float(g3) + 0.9, "start": old - 7200, "end": old - 3600})
    for bad in ({"start": old, "end": old - 60}, {"start": old - 30, "end": old}, {"start": old - 3 * 86400, "end": old},
                {"start": int(now), "end": int(now) + 7200}, {"start": "gestern", "end": old}, {"start": True, "end": old},
                {"end": old}, {"start": 100, "end": 200}, {"start": None, "end": old}, {"start": [1], "end": old},
                {"start": 1e300, "end": 1e300 + 100}, {"start": -1e300, "end": old}):
        post("/api/session/add", dict(bad, game_id=g4))
    for gid in ("x", None, [1], 999999, True, 1.5):
        post("/api/session/add", {"game_id": gid, "start": old - 3600, "end": old})
    post("/api/session/add", raw=b'{"game_id": 1e400, "start": 1, "end": 2}')
    post("/api/session/add", raw=b'{"game_id": 99999999999999999999999, "start": 1, "end": 2}')
    post("/api/session/add", {"start": old - 3600, "end": old})
    sid = s_closed[0]
    post(f"/api/session/{sid}/edit", {"start": end - 1800, "end": end})
    post(f"/api/session/{sid}/edit", {"start": end - 600, "end": end + 10})
    post(f"/api/session/{sid}/edit", {"start": "x", "end": end})
    post(f"/api/session/{s_closed[1]}/edit", {"start": end - 1700, "end": end - 100})  # überschneidet sich evtl.
    post("/api/session/999999/edit", {"start": end - 600, "end": end})
    post(f"/api/session/{s_closed[2]}/delete")
    post(f"/api/session/{s_closed[2]}/delete")
    post("/api/session/999999/delete")
    post("/api/session/99999999999999999999999/delete")
    # Zusammenführen (mit Sicherung vorher)
    post(f"/api/game/{g4}/merge", {"into": g3})
    post(f"/api/game/{g4}/merge", {"into": g3})
    post(f"/api/game/{g3}/merge", {"into": g3})
    for into in ("x", None, [1], 999999, f" {g1} "):
        post(f"/api/game/{games[5]}/merge", {"into": into})
    post(f"/api/game/{games[6]}/merge", {"into": True})
    post(f"/api/game/{games[7]}/merge", {"into": float(g0) + 0.5})
    post(f"/api/game/{games[8]}/merge", raw=b'{"into": 1e400}')
    post("/api/game/999999/merge", {"into": g0})
    get("/api/games")
    # Steam-Spielzeit von vorher
    post("/api/steam/import")
    post("/api/steam/import/remove")
    post("/api/steam/import/remove")
    post("/api/steam/import", {"egal": 1})
    # Wochenrückblick
    for week in ("2026-11-23", "quatsch", 20261123, None, "2000-01-03", "2999-01-01x", "٢٠٢٦-١١-٢٣", ["2026-11-23"]):
        post("/api/weekly/seen", {"week": week})
    post("/api/weekly/seen", {})
    # Sicherung, Kopie, Fenster, Update
    post("/api/backup")
    post("/api/backup", {"egal": True})
    post("/api/copy/switch")
    post("/api/window/show")
    post("/api/update/install")
    get("/api/update/check")
    post("/api/update/install")
    # Bibliothek: eigener Ordner, ausschließen, manuelles Spiel
    post("/api/settings", {"extra_folders": [str(folder), f' "{folder}" ', str(folder) + "/", ""]})
    get("/api/settings")
    post("/api/library/ignore", {"key": "folder:" + str(folder / "Spiel A"), "ignored": True})
    post("/api/library/ignore", {"key": "folder:" + str(folder / "Spiel A"), "ignored": 0})
    post("/api/library/ignore", {"key": "folder:" + str(folder / "Spiel B")})
    post("/api/library/ignore", {"key": "steam:730"})
    post("/api/library/ignore", {"key": f"steam:{1086940}", "ignored": False})
    post("/api/library/ignore", {"key": "gibt:esnicht"})
    post("/api/library/ignore", {})
    post("/api/library/ignore", {"key": 5})
    for body in ({"exe": "/opt/spiel/spiel.exe", "name": "Mein Spiel"}, {"exe": "/opt/spiel/spiel.exe", "name": "Neu"},
                 {"exe": "/opt/x/ohne-endung", "name": "Ohne"}, {"exe": "x.exe"}, {"name": "y"}, {"exe": " ", "name": "z"},
                 {"exe": "/opt/a.exe", "name": "n" * 201}, {"exe": 5, "name": 6}):
        post("/api/games/add", body)
    get("/api/settings")
    # Einstellungen
    for body in ({"paused": True}, {"paused": "ja"}, {"paused": 0}, {"theme": "light"}, {"theme": "pink"}, {"theme": 5},
                 {"theme": None}, {"paused": True, "theme": "bunt"}, {"extra_folders": "abc"}, {"extra_folders": [1]},
                 {"extra_folders": ["/gibt/es/nicht", "/auch/nicht"]}, {"extra_folders": []}, {"update_auto": 1},
                 {"update_auto": ""}, {"weekly_review": False}, {"weekly_review": [0]}, {"tray_show_game": None},
                 {"break_reminder_hours": 2}, {"break_reminder_hours": 3.0}, {"break_reminder_hours": 1.5},
                 {"break_reminder_hours": "2"}, {"break_reminder_hours": True}, {"break_reminder_hours": None},
                 {"break_reminder_hours": 5}, {"break_reminder_hours": -1}, {"autostart": True}, {"autostart": False},
                 {"theme": "system", "unbekannt": 1}, {}):
        post("/api/settings", body)
    # Kaputte Anfragen
    for raw in (b"{nope", b"[1, 2]", b"null", b"", b"\xff\xfe", b"\xef\xbb\xbf{}", b'{"theme": "pink", "theme": "dark"}',
                b"  ", b'"text"', b'{"x": ' + b"1" * 400 + b"}", b'{"x": "' + b"a" * 70000 + b'"}'):
        post("/api/settings", raw=raw)
    post("/api/settings", {"paused": False}, api=False)
    post("/api/gibts-nicht")
    post("/")
    post("/api/game/1/cover/")
    post("/API/SETTINGS")
    get("/api/settings")
    get("/api/status")
    get("/api/overview?range=all")
    get("/api/sessions?limit=5000")
    get("/api/export.csv")
    return c


def http_post_scene(dotnet, tmp, now, report):
    """Dieselbe Folge von POST-Aufrufen gegen beide Server, danach Datenbanken, Sicherungen und Bilder vergleichen."""
    src = tmp / "http-post-src.db"
    db = Database(src)
    demo.fill(db, now=now, seed=42)
    demo.start_running(db, now=now)
    games = [g["id"] for g in db.games()]
    sessions = [s["id"] for s in db.game_sessions(games[0]) if not s["open"]][-3:]
    db.close()
    steam = tmp / "Steam"
    f = steam / "userdata" / "1" / "config" / "localconfig.vdf"
    f.parent.mkdir(parents=True)
    f.write_text(LOCALCONFIG, encoding="utf-8")
    spiele = tmp / "spiele"
    for n in ("Spiel A", "Riot Client", "Launcher", "Spiel B", ".versteckt"):
        (spiele / n).mkdir(parents=True)
    (spiele / "datei.txt").write_text("x")
    cases = post_cases(games, sessions, spiele, now)

    rel, rel_url = fake_release()
    (tmp / "http-post").mkdir()
    py = cs = None
    diffs, n = [], 0
    try:
        py, cs = start_servers(dotnet, tmp / "http-post", now, src, False, rel_url, steam=steam)
        for method, path, body, api in cases:
            shown = body if not isinstance(body, bytes) or len(body) < 60 else body[:40] + b"..."
            label = f"{method} {path} {shown!r}"[:160] + ("" if api else " (ohne Header)")
            a = py.request(method, path, body=body, api=api)
            b = cs.request(method, path, body=body, api=api)
            n += compare_response(label, a, b, py, cs, diffs)
            if a[0] >= 500 or b[0] >= 500:
                n += 0  # interne Fehler sind erlaubt, wenn beide gleich antworten (Python: OverflowError)
        quit_a = py.request("POST", "/api/quit", {})
        quit_b = cs.request("POST", "/api/quit", {})
        n += compare_response("POST /api/quit", quit_a, quit_b, py, cs, diffs)
    finally:
        for srv in (py, cs):
            if srv:
                srv.stop()
        rel.shutdown()
    a, b = dump_tables(py.data / "novatally.db"), dump_tables(cs.data / "novatally.db")
    compare(a, b, "db", diffs)
    n += count_values(a)
    for sub in ("backups", "art"):
        fa, fb = folder_files(py.data / sub), folder_files(cs.data / sub)
        if sub == "backups":  # Sicherungen: gleiche Namen; Inhalt prüft der Tabellenvergleich der letzten
            fa, fb = sorted(fa), sorted(fb)
        compare(fa, fb, sub, diffs)
        n += count_values(fa)
    report.append(("http-post", now, n, diffs))
    return len(cases)


# ------------------------------------------------------------------ Bibliotheks-Parser
VDF_SAMPLES = {
    "einfach.vdf": '"a"\n{\n\t"b"\t\t"c"\n}\n',
    "verschachtelt.vdf": LOCALCONFIG,
    "kommentare.vdf": '// Kopf\n"a" { "x" "1" [$WIN32] "x" "2" // Rest\n "y" "\\"z\\"" }\n"a" { "w" "3" }\n"b" "c"\n',
    "kaputt.vdf": '"a" { "apps" { "1" { "Playtime" "x" ',
    "nur_klammern.vdf": '}}} { "a" "b" } "c"',
    "leer.vdf": "",
    "bom_crlf.vdf": '\ufeff"Root"\r\n{\r\n\t"Name"\t"Ünïcødé 🎮"\r\n\t"Leer"\t""\r\n}\r\n',
    "ohne_anfuehrung.vdf": 'Root { Key Value "apps" { 12 { Playtime 7 } } }',
    "grossklein.vdf": '"userlocalconfigstore" { "SOFTWARE" { "valve" { "STEAM" { "APPS" { "5" { "PLAYTIME" "9" } '
                      '"6" { "playtime" "-1" } "7" { "Playtime" "1e3" } "٣" { "Playtime" "٤٢" } '
                      '"8" { "Playtime" " 12 " } "9" { "Playtime" "99999999999999999999" } } } } } }',
    "apps_tief.vdf": '"x" { "y" { "z" { "apps" { "1" { "Playtime" "5" } } } } "apps" "text" }',
    "doppelt.vdf": '"a" "1"\n"a" { "b" "2" }\n"a" "3"\n"c" { "d" "4" }\n"c" "5"\n',
}
ACF_SAMPLES = {
    "normal.acf": '"AppState"\n{\n\t"appid"\t\t"730"\n\t"name"\t\t"Counter-Strike 2"\n\t"installdir"\t\t"Counter-Strike Global Offensive"\n}\n',
    "gross.acf": '"AppState"\n{\n "AppID" "7"\n "Name" "x"\n "name" "Spiel"\n "InstallDir" "D:\\\\Spiele\\\\X"\n}',
    "unvollstaendig.acf": '"AppState" { "appid" "1" }',
    "leer.acf": "",
    "unicode.acf": '"appid" "2"\n"name" "Ärger – 2 ™"\n"installdir" "Ärger"\n',
}
LIBRARYFOLDERS_SAMPLES = {
    "neu.vdf": '"libraryfolders"\n{\n "0"\n {\n  "path"  "C:\\\\Program Files (x86)\\\\Steam"\n  "label" ""\n }\n'
               ' "1"\n {\n  "path"  "D:\\\\SteamLibrary"\n }\n}\n',
    "alt.vdf": '"LibraryFolders"\n{\n "TimeNextStatsReport" "1"\n "1" "E:\\\\Games"\n}\n',
    "leer.vdf": "",
    "PATH.vdf": '"PATH" "X:\\\\A"\n"path"\t"Y:\\\\B\\\\"\n',
}


def write_library_samples(tmp):
    """Beispieldateien und -ordner anlegen; liefert die Spezifikation für `NovaTally.Cli library`."""
    spec = {k: [] for k in ("parse_vdf", "parse_acf", "parse_libraryfolders", "steam_games", "steam_playtimes",
                            "epic_games", "subfolder_games", "scan")}
    for group, samples in (("parse_vdf", VDF_SAMPLES), ("parse_acf", ACF_SAMPLES),
                           ("parse_libraryfolders", LIBRARYFOLDERS_SAMPLES)):
        folder = tmp / group
        folder.mkdir()
        for name, text in samples.items():
            (folder / name).write_text(text, encoding="utf-8", newline="")
            spec[group].append(str(folder / name))
    # Steam: zwei Bibliotheken, Ausschlüsse, doppelt genannte Bibliothek, kaputtes Manifest
    steam, lib2 = tmp / "Steam", tmp / "Bib2"
    for d in (steam / "steamapps", lib2 / "steamapps"):
        d.mkdir(parents=True)
    (steam / "steamapps" / "libraryfolders.vdf").write_text(
        f'"libraryfolders"\n{{\n "0" {{ "path" "{steam}" }}\n "1" {{ "path" "{lib2}/" }}\n "2" {{ "path" "{lib2}" }}\n}}\n')
    for folder, appid, name, inst in ((steam, "730", "Counter-Strike 2", "Counter-Strike Global Offensive"),
                                      (steam, "228980", "Steamworks Common Redistributables", "Steamworks Shared"),
                                      (lib2, "1145350", "Hades II", "Hades II"),
                                      (lib2, "1493710", "Proton Experimental", "Proton - Experimental"),
                                      (lib2, "431960", "Wallpaper Engine", "wallpaper_engine"),
                                      (lib2, "1", "Some SDK Tool", "sdk"), (lib2, "2", "Ohne Ordner", ""),
                                      (lib2, "3", "Ärger", "Ärger")):
        (folder / "steamapps" / f"appmanifest_{appid}.acf").write_text(
            f'"AppState"\n{{\n "appid"  "{appid}"\n "name"  "{name}"\n "installdir"  "{inst}"\n}}\n', encoding="utf-8")
    (lib2 / "steamapps" / "appmanifest_kaputt.acf").write_bytes(b"\xff\xfe\x00")
    spec["steam_games"] += [str(steam), str(tmp / "fehlt"), ""]
    # Steam-Spielzeit: neuestes Konto zählt
    for account, text, mtime in (("111", LOCALCONFIG, 1_700_000_000), ("222", VDF_SAMPLES["grossklein.vdf"], 1_700_000_500),
                                 ("333", "", 1_600_000_000)):
        f = steam / "userdata" / account / "config" / "localconfig.vdf"
        f.parent.mkdir(parents=True)
        f.write_text(text, encoding="utf-8")
        os.utime(f, (mtime, mtime))
    (steam / "userdata" / "datei").write_text("x")
    spec["steam_playtimes"] += [str(steam), str(tmp / "fehlt"), str(lib2)]
    # Epic
    epic = tmp / "epic"
    epic.mkdir()
    items = {
        "a.item": {"DisplayName": "Fortnite", "InstallLocation": "/x/Fortnite", "AppName": "Fortnite"},
        "b.item": "kaputt",
        "c.item": {"DisplayName": "UE", "InstallLocation": "/x/UE_5.3", "AppName": "UE_5.3"},
        "d.item": {"DisplayName": "Tool", "InstallLocation": "/x/Tool", "bIsExecutable": False},
        "e.item": {"DisplayName": "", "InstallLocation": "/x/Leer"},
        "f.item": {"DisplayName": "Ärger", "InstallLocation": "/x//Ärger/./", "bIsExecutable": 0},
        "g.item": {"DisplayName": "Zahl", "InstallLocation": "/x/Zahl", "bIsExecutable": "ja", "AppName": None},
        "h.item": {"DisplayName": "Liste", "InstallLocation": "/x/Liste", "AppName": ["UE_"]},
        "i.item": {"DisplayName": "Groß", "InstallLocation": "/X/GROSS/", "AppName": "ue_klein"},
    }
    for name, data in items.items():
        (epic / name).write_text(data if isinstance(data, str) else json.dumps(data, ensure_ascii=False), encoding="utf-8")
    (epic / "unterordner.item").mkdir()
    epic_bad = tmp / "epic-kaputt"
    epic_bad.mkdir()
    (epic_bad / "a.item").write_text("[1, 2]")
    spec["epic_games"] += [str(epic), str(epic_bad), str(tmp / "fehlt")]
    # Unterordner
    spiele = tmp / "spiele"
    for n in ("Spiel A", "Riot Client", "Launcher", "Spiel B", ".versteckt", "Ärger", "Zeta", "zeta", "$RECYCLE.BIN",
              "Épée", "🎮 Spiel", "a" * 100):
        (spiele / n).mkdir(parents=True)
    (spiele / "datei.txt").write_text("x")
    (spiele / "Verweis").symlink_to(spiele / "Spiel A")
    spec["subfolder_games"] += [str(spiele), str(tmp / "fehlt"), str(spiele / "datei.txt"), str(spiele) + "/"]
    spec["scan"] += [str(spiele), str(spiele) + "/", str(tmp / "fehlt"), str(steam / "steamapps")]
    # Installierte Programme
    root = "/pf86"
    spec["uninstall_games"] = [
        {"DisplayName": "Path of Exile", "Publisher": "Grinding Gear Games", "InstallLocation": None,
         "DisplayIcon": f'"{root}/Grinding Gear Games/Path of Exile/PathOfExile.exe",0'},
        {"DisplayName": "Diablo IV", "Publisher": "Blizzard Entertainment", "InstallLocation": f"{root}/Diablo IV/"},
        {"DisplayName": "Dragon Age: Origins", "Publisher": "Electronic Arts", "InstallLocation": f"{root}/Dragon Age"},
        {"DisplayName": "Riot Vanguard", "Publisher": "Riot Games, Inc.", "InstallLocation": f"{root}/Riot Vanguard"},
        {"DisplayName": "Battle.net", "Publisher": "Blizzard Entertainment", "InstallLocation": f"{root}/Battle.net"},
        {"DisplayName": "EA app", "Publisher": "Electronic Arts", "InstallLocation": f"{root}/EA"},
        {"DisplayName": "Origin", "Publisher": "Electronic Arts", "InstallLocation": f"{root}/Origin"},
        {"DisplayName": "Rockstar Games Launcher", "Publisher": "Rockstar Games", "InstallLocation": f"{root}/RGL"},
        {"DisplayName": "Notepad++", "Publisher": "Notepad++ Team", "InstallLocation": f"{root}/npp"},
        {"DisplayName": "Kaputt", "Publisher": "Blizzard Entertainment", "InstallLocation": "/"},
        {"DisplayName": "Ohne Ort", "Publisher": "Wargaming.net", "InstallLocation": "", "DisplayIcon": "x.ico"},
        {"DisplayName": None, "Publisher": "Blizzard Entertainment", "InstallLocation": f"{root}/X"},
        {"DisplayName": "  World of Tanks  ", "Publisher": "WARGAMING.NET", "InstallLocation": f' "{root}/WoT" '},
        {"DisplayName": "Genshin Impact", "Publisher": "COGNOSPHERE PTE. LTD.", "InstallLocation": None,
         "DisplayIcon": f"{root}/Genshin/launcher.EXE"},
        {"DisplayName": "Cyberpunk 2077", "Publisher": "CD PROJEKT RED", "InstallLocation": f"{root}/Games/Launcher"},
        {"DisplayName": "Warframe", "Publisher": "Digital Extremes", "InstallLocation": None, "DisplayIcon": "warframe.exe"},
        {"DisplayName": "Ohne Hersteller", "Publisher": None, "InstallLocation": f"{root}/OH"},
        {"DisplayName": "Diablo IV", "Publisher": "Blizzard Entertainment", "InstallLocation": f"{root}//Diablo IV"},
    ]
    spec["ignored"] = ["steam:730", "folder:" + os.path.normpath(str(spiele / "Zeta")), "gibt:esnicht"]
    return spec


def py_library(spec):
    """Dasselbe wie `NovaTally.Cli library` mit novatally/library.py."""
    def entries(es):
        return [list(e) for e in es]

    def epic(d):
        try:
            return entries(library.epic_games(d))
        except (AttributeError, TypeError):
            return "Fehler"

    vdfs = [library.parse_vdf(Path(f).read_text(encoding="utf-8", errors="replace")) for f in spec["parse_vdf"]]
    uninstall = library.uninstall_games(spec["uninstall_games"])
    scanned = library.scan(spec["scan"])
    out = {
        "parse_vdf": vdfs,
        "steam_app_playtimes": [library.steam_app_playtimes(v) for v in vdfs],
        "parse_acf": [library.parse_acf(Path(f).read_text(encoding="utf-8", errors="replace")) for f in spec["parse_acf"]],
        "parse_libraryfolders": [library.parse_libraryfolders(Path(f).read_text(encoding="utf-8", errors="replace"))
                                 for f in spec["parse_libraryfolders"]],
        "steam_games": [entries(library.steam_games(d)) for d in spec["steam_games"]],
        "steam_playtimes": [library.steam_playtimes(d) for d in spec["steam_playtimes"]],
        "epic_games": [epic(d) for d in spec["epic_games"]],
        "subfolder_games": [entries(library.subfolder_games(d, "custom")) for d in spec["subfolder_games"]],
        "uninstall_games": entries(uninstall),
        "scan": entries(scanned),
        "summarize": library.summarize(scanned + uninstall, spec["ignored"]),
    }
    return json.loads(json.dumps(out))


def library_scene(dotnet, tmp, report):
    tmp.mkdir()
    spec = write_library_samples(tmp)
    spec_file = tmp / "spec.json"
    spec_file.write_text(json.dumps(spec, ensure_ascii=False), encoding="utf-8")
    saved = {k: os.environ.pop(k) for k in GENERIC_ENV if k in os.environ}  # C# liest im Vergleich keine Umgebung
    try:
        expected = py_library(spec)
    finally:
        os.environ.update(saved)
    actual = json.loads(cs(dotnet, "library", spec_file))
    diffs = []
    compare(expected, actual, "", diffs)
    report.append(("library", NOWS[0], count_values(expected), diffs))


# ------------------------------------------------------------------ Tracker
def tracker_steps(base):
    """Ablauf für die Szene „tracker“: Schnappschüsse (pid, name, exe) und Aktionen, Zeiten ab base."""
    sp = "/spiele"
    hades, factorio = f"{sp}/steamapps/common/Hades II", f"{sp}/steamapps/common/Factorio"
    indie, bonus, lol = f"{sp}/Indie", f"{sp}/Indie/Bonus", f"{sp}/Riot Games/League of Legends"
    uni = f"{sp}/Ünïcødé 🎮 Spiel"
    noise = [(4, "System", None), (900, "explorer.exe", "/windows/explorer.exe"), (901, "x", None),
             (902, "steam.exe", f"{sp}/steam.exe"), (903, "UnityCrashHandler64.exe", f"{hades}/UnityCrashHandler64.exe"),
             (904, "setup.exe", f"{factorio}/setup.exe"), (905, "vgc.exe", f"{indie}/vgc.exe"),
             (906, "Indie2.exe", f"{sp}/Indie2/Indie2.exe")]
    h = [(100, "Hades2.exe", f"{hades}/Ship/Hades2.exe"), (101, "helper.exe", f"{hades}/tools/helper.exe")]
    f_launcher = (200, "launcher.exe", f"{factorio}/launcher.exe")
    f_game = (201, "factorio.exe", f"{factorio}/bin/Factorio.EXE")
    client = [(300, "LeagueClient.exe", f"{lol}/LeagueClient.exe"), (301, "LeagueClientUx.exe", f"{lol}/LeagueClientUx.exe")]
    match = (302, "League of Legends.exe", f"{lol}/Game/League of Legends.exe")
    b = (400, "b.exe", f"{bonus}/b.exe")
    i = (401, "i.exe", f"{indie}/i.exe")
    u = (500, "Spiel – Ü.exe", f"{uni}/Spiel – Ü.exe")
    manual_exe = "/irgendwo/MeinSpiel/game.exe"

    def ticks(a, z, procs, step=5):
        return {"op": "ticks", "from": base + a, "to": base + z, "step": step, "procs": [list(p) for p in procs]}

    def tick(t, procs=None):
        d = {"op": "tick", "t": base + t}
        if procs is not None:
            d["procs"] = [list(p) for p in procs]
        return d

    return [
        ticks(0, 300, noise + h),                                  # Hades mit Hilfsprogramm
        ticks(305, 400, noise + h[1:] + [f_launcher]),              # nur noch das Hilfsprogramm, dazu Factorio
        ticks(405, 440, noise + [f_launcher]),                      # Hades endet
        tick(445, noise),                                           # Factorio endet
        ticks(450, 900, noise + h + [u], step=7),                   # Unicode-Ordner
        ticks(4300, 4330, noise + [i]),                             # nach einer Lücke: Indie 30 s – zu kurz, verworfen
        ticks(4500, 4800, noise + h + [u]),                         # Standby-Lücke
        tick(4860, noise + h),                                      # kleine Verzögerung, keine Lücke
        {"op": "setting", "key": "paused", "value": True},
        ticks(4865, 5000, noise + h),
        {"op": "setting", "key": "paused", "value": False},
        ticks(5005, 5200, noise + h),
        {"op": "ignore", "key": "steam:1145350", "value": True},    # Hades ausgeblendet
        ticks(5205, 5400, noise + h),
        {"op": "ignore", "key": "steam:1145350", "value": False},
        ticks(5405, 5600, noise + h),
        {"op": "manual", "exe": manual_exe, "name": "Mein Spiel"},
        ticks(5605, 5800, noise + [(600, "game.exe", manual_exe)]),
        ticks(5805, 6000, noise + [(601, "GAME.exe", None)]),       # ohne lesbaren Pfad: über den Namen
        ticks(6005, 6700, noise + client),                          # LoL: nur der Client
        ticks(6705, 8200, noise + client + [match], step=10),       # Match
        ticks(8210, 8600, noise + client),
        ticks(8605, 9000, noise + [b]),                             # Bonus läuft
        {"op": "merge", "src": "folder:bonus", "dst": "folder:indie", "name": "Indie", "t": base + 9001},
        ticks(9005, 9300, noise + [b, i]),                          # alter und neuer Ordner zählen fürs Ziel
        {"op": "only_exe", "key": "steam:427520", "exe": "Factorio.exe"},
        ticks(9305, 9700, noise + [f_launcher]),                    # nur der Launcher: zählt nicht
        ticks(9705, 10100, noise + [f_launcher, f_game]),
        {"op": "only_exe", "key": "steam:427520", "exe": None},
        ticks(10105, 10300, noise + [f_launcher]),
        {"op": "setting", "key": "extra_folders", "value": ["/mehr"]},
        {"op": "rescan"},
        ticks(10305, 10500, noise + h + [i]),
        {"op": "close_all", "t": base + 10502},
        ticks(10600, 10800, noise + h + client + [match]),          # bleibt offen
    ]


def tracker_scene(dotnet, tmp, now, report):
    from unittest import mock

    from novatally.tracker import Tracker

    tmp.mkdir()
    sp = "/spiele"
    entries = [[f"{sp}/steamapps/common/Hades II", "steam:1145350", "Hades II", "steam", "1145350"],
               [f"{sp}/steamapps/common/Factorio", "steam:427520", "Factorio", "steam", "427520"],
               [f"{sp}/Indie", "folder:indie", "Indie", "custom", None],
               [f"{sp}/Indie/Bonus", "folder:bonus", "Bonus", "custom", None],
               [f"{sp}/Riot Games/League of Legends", "folder:lol", "League of Legends", "riot", None],
               [f"{sp}/Ünïcødé 🎮 Spiel/", "folder:uni", "Ünïcødé 🎮", "custom", None]]
    steps = tracker_steps(now)
    py_db, cs_db = tmp / "py.db", tmp / "cs.db"
    # Python
    clock = [0.0]

    class Src:
        procs = []

        def snapshot(self):
            return [tuple(p) for p in self.procs]

    src = Src()
    with mock.patch("time.time", lambda: clock[0]):
        db = Database(py_db)
        tr = Tracker(db, src, scan=lambda extra: [library.LibraryEntry(*e) for e in entries], clock=lambda: clock[0])
        for step in steps:
            if "t" in step:
                clock[0] = step["t"]
            if "procs" in step:
                src.procs = step["procs"]
            op = step["op"]
            if op == "tick":
                tr.tick(clock[0])
            elif op == "ticks":
                x = step["from"]
                while x <= step["to"]:
                    clock[0] = x
                    tr.tick(x)
                    x += step["step"]
            elif op == "setting":
                db.set_setting(step["key"], step["value"])
            elif op == "ignore":
                db.set_ignored(db.game_by_key(step["key"])["id"], step["value"])
            elif op == "merge":
                a = db.game_by_key(step["src"])
                b = db.game_by_key(step["dst"]) or db.get_or_create_game(step["dst"], step["name"], "custom")
                db.merge_games(a["id"], b["id"])
                tr.rekey(a["key"], b["key"])
            elif op == "manual":
                db.add_manual_game(step["exe"], step["name"])
                tr.force_rescan()
            elif op == "only_exe":
                db.set_only_exe(db.game_by_key(step["key"])["id"], step["exe"])
            elif op == "rescan":
                tr.force_rescan()
            elif op == "close_all":
                tr.close_all(clock[0])
            else:
                raise ValueError(op)
        db.close()
    # C#
    spec = tmp / "tracker.json"
    spec.write_text(json.dumps({"db": str(cs_db), "entries": entries, "steps": steps}, ensure_ascii=False), encoding="utf-8")
    cs(dotnet, "tracker", spec)
    expected, actual = dump_tables(py_db), dump_tables(cs_db)
    diffs = []
    compare(expected, actual, "", diffs)
    sessions = len(expected.get("sessions", []))
    if sessions < 15:
        diffs.append(f"zu wenige Sitzungen im Ablauf ({sessions}) – Szene prüft zu wenig")
    report.append(("tracker", now, count_values(expected), diffs))


GENERIC_ENV = ("ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "SystemRoot", "windir", "APPDATA", "LOCALAPPDATA",
               "USERPROFILE", "PROGRAMDATA", "PUBLIC")


def integrity(path):
    con = sqlite3.connect(path)
    try:
        return con.execute("PRAGMA integrity_check").fetchone()[0]
    finally:
        con.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--keep", action="store_true", help="Datenbanken im Temp-Ordner behalten")
    parser.add_argument("--no-build", action="store_true", help="CLI nicht neu bauen")
    opts = parser.parse_args()
    dotnet = find_dotnet()
    if not opts.no_build or not CLI_DLL.exists():
        build_cli(dotnet)
    tmp = Path(tempfile.mkdtemp(prefix="novatally-parity-"))
    report = []
    try:
        for now in NOWS:
            day = datetime.fromtimestamp(now).strftime("%Y%m%d-%H%M")
            # 1. Demo-DB von Python
            folder = tmp / f"py-{day}"
            folder.mkdir()
            path = folder / "novatally.db"
            db = Database(path)
            demo.fill(db, now=now, seed=42)
            demo.start_running(db, now=now)
            db.close()
            check(dotnet, "python-demo", path, now, report)
            # 2. Dieselbe DB, von C# bearbeitet – Python muss sie lesen können
            cs(dotnet, "edit", path, "--now", now)
            check(dotnet, "cs-edit", path, now, report)
            assert integrity(path) == "ok"
            # 3. Demo-DB von C#
            folder = tmp / f"cs-{day}"
            folder.mkdir()
            path = folder / "novatally.db"
            cs(dotnet, "demo", path, "--now", now)
            check(dotnet, "cs-demo", path, now, report)
        # 4. Alte Schema-Stände, von C# ergänzt
        for fixture in sorted(FIXTURES.glob("schema-*.db")):
            folder = tmp / fixture.stem
            folder.mkdir()
            path = folder / "novatally.db"
            shutil.copy(fixture, path)
            cs(dotnet, "migrate", path)
            cols = [r[1] for r in sqlite3.connect(path).execute("PRAGMA table_info(games)")]
            assert "merged_into" in cols, cols
            check(dotnet, fixture.stem, path, NOWS[0], report)
        # 5. Bibliotheks-Parser
        library_scene(dotnet, tmp / "library", report)
        # 6. Tracker: dieselben Prozesse und Zeitpunkte, danach dieselbe Datenbank
        for now in NOWS:
            tracker_scene(dotnet, tmp / datetime.fromtimestamp(now).strftime("tracker-%Y%m%d"), now, report)
        # 7. Beide Server über HTTP
        for now in NOWS:
            folder = tmp / datetime.fromtimestamp(now).strftime("http-%Y%m%d")
            folder.mkdir()
            http_get_scene(dotnet, folder, now, report)
            http_post_scene(dotnet, folder, now, report)
    finally:
        if opts.keep:
            print("Datenbanken:", tmp)
        else:
            shutil.rmtree(tmp, ignore_errors=True)

    failed = 0
    for name, now, n, diffs in report:
        stamp = datetime.fromtimestamp(now).strftime("%d.%m.%Y %H:%M")
        print(f"{'OK ' if not diffs else 'ROT'} {name:<16} {stamp}  {n} Werte verglichen, {len(diffs)} Abweichungen")
        for d in diffs[:15]:
            print("     ", d)
        failed += bool(diffs)
    total = sum(n for _, _, n, _ in report)
    print(f"\n{len(report)} Szenen, {total} Werte, {failed} mit Abweichungen")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
