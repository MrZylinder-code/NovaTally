"""Tests für Datenpflege (1.7.0): Spiele zusammenführen, Sitzungen bearbeiten/nachtragen, Sicherungen."""

import json
import os
import socket
import sqlite3
import sys
import tempfile
import time
import unittest
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from novatally import backup, demo, stats  # noqa: E402
from novatally.db import Database  # noqa: E402
from novatally.library import LibraryEntry  # noqa: E402
from novatally.server import AppContext, start_server  # noqa: E402
from novatally.tracker import Tracker, is_ignored_exe  # noqa: E402

GAMES = os.sep + "spiele"
OLD = os.path.join(GAMES, "C", "Path of Exile")      # alter Ort
NEW = os.path.join(GAMES, "D", "Path of Exile")      # nach dem Umzug
TOOL = os.path.join(GAMES, "D", "Werkzeug")
ENTRIES = [
    LibraryEntry(OLD, "folder:old", "Path of Exile", "ggg", None),
    LibraryEntry(NEW, "folder:new", "Path of Exile (D)", "ggg", None),
    LibraryEntry(TOOL, "folder:tool", "Werkzeug", "custom", None),
]


class FakeSource:
    def __init__(self):
        self.procs = []

    def snapshot(self):
        return list(self.procs)


class Basis(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db = Database(Path(self.tmp.name) / "t.db")
        self.src = FakeSource()
        self.tr = Tracker(self.db, self.src, scan=lambda extra: ENTRIES)

    def tearDown(self):
        self.db.close()
        self.tmp.cleanup()

    def run_ticks(self, start, stop, step=5):
        t = start
        while t <= stop:
            self.tr.tick(t)
            t += step

    def play(self, folder, start, stop, exe="PathOfExile.exe"):
        self.src.procs = [(hash(folder) % 1000 + 10, exe, os.path.join(folder, exe))]
        self.run_ticks(start, stop)
        self.src.procs = []
        self.tr.tick(stop + 5)


class ZusammenfuehrenTest(Basis):
    def test_sitzungen_wandern_und_programm_zaehlt_kuenftig_fuers_ziel(self):
        self.play(OLD, 0, 600)
        self.play(NEW, 10_000, 10_600)
        old, new = self.db.game_by_key("folder:old"), self.db.game_by_key("folder:new")
        self.assertEqual(self.db.merge_games(old["id"], new["id"]), 1)

        self.assertEqual([g["id"] for g in self.db.games()], [new["id"]])  # alter Eintrag ist weg
        self.assertEqual(len(self.db.game_sessions(new["id"])), 2)
        self.assertEqual(self.db.game_exes(new["id"])[0]["exe"], "pathofexile.exe")
        self.assertEqual(self.db.alias_map(), {"folder:old": "folder:new"})
        self.assertEqual(self.db.resolve(old["id"])["id"], new["id"])

        # Läuft das Spiel noch einmal vom alten Ort, zählt es für das Ziel
        self.play(OLD, 20_000, 20_600)
        self.assertEqual(len(self.db.game_sessions(new["id"])), 3)
        self.assertEqual(self.db.game_sessions(old["id"]), [])

        detail = stats.game_detail(self.db, old["id"])  # alte Spielseite zeigt das Ziel
        self.assertEqual(detail["id"], new["id"])

    def test_keine_ketten(self):
        tool = self.db.get_or_create_game("folder:tool", "Werkzeug", "custom")
        old = self.db.get_or_create_game("folder:old", "A", "ggg")
        new = self.db.get_or_create_game("folder:new", "B", "ggg")
        self.db.merge_games(old["id"], new["id"])
        self.db.merge_games(new["id"], tool["id"])
        self.assertEqual(self.db.game(old["id"])["merged_into"], tool["id"])
        self.assertEqual(self.db.alias_map(), {"folder:old": "folder:tool", "folder:new": "folder:tool"})
        with self.assertRaises(LookupError):
            self.db.merge_games(old["id"], tool["id"])  # schon zusammengeführt
        with self.assertRaises(ValueError):
            self.db.merge_games(tool["id"], tool["id"])

    def test_ueberschneidungen_zaehlen_nicht_doppelt(self):
        a = self.db.get_or_create_game("folder:old", "Launcher-Ordner", "ggg")
        b = self.db.get_or_create_game("folder:new", "Spiel", "ggg")
        self.db.insert_sessions([(a["id"], 1000, 2000), (a["id"], 5000, 5100)])
        self.db.insert_sessions([(b["id"], 1500, 2500), (b["id"], 1600, 1700), (b["id"], 3000, 3600)])
        self.db.merge_games(a["id"], b["id"])
        got = [(s["start"], s["end"]) for s in reversed(self.db.game_sessions(b["id"]))]
        self.assertEqual(got, [(1000, 2500), (3000, 3600), (5000, 5100)])

    def test_laufende_sitzung_laeuft_weiter(self):
        self.play(NEW, 0, 600)
        self.src.procs = [(7, "PathOfExile.exe", os.path.join(OLD, "PathOfExile.exe"))]
        self.run_ticks(1000, 1300)
        old, new = self.db.game_by_key("folder:old"), self.db.game_by_key("folder:new")
        self.db.merge_games(old["id"], new["id"])
        self.tr.rekey("folder:old", "folder:new")
        self.run_ticks(1305, 1500)
        self.src.procs = []
        self.tr.tick(1505)
        got = [(s["start"], s["end"]) for s in reversed(self.db.game_sessions(new["id"]))]
        self.assertEqual(got, [(0, 605), (1000, 1505)])  # eine durchgehende Sitzung, nicht zwei

    def test_beide_laufen_beim_zusammenfuehren(self):
        # Launcher-Ordner und Spielordner laufen gleichzeitig; die gemeinsame Zeit darf nur einmal zählen
        self.src.procs = [(7, "PathOfExile.exe", os.path.join(NEW, "PathOfExile.exe"))]
        self.run_ticks(0, 95)
        self.src.procs.append((8, "PathOfExile.exe", os.path.join(OLD, "PathOfExile.exe")))
        self.run_ticks(100, 300)
        old, new = self.db.game_by_key("folder:old"), self.db.game_by_key("folder:new")
        self.db.merge_games(old["id"], new["id"])
        self.tr.rekey("folder:old", "folder:new")
        self.run_ticks(305, 600)
        self.src.procs = []
        self.tr.tick(605)
        got = [(s["start"], s["end"]) for s in self.db.game_sessions(new["id"])]
        self.assertEqual(got, [(0, 605)])

    def test_laufende_quelle_ueberschneidet_abgeschlossene_sitzung_des_ziels(self):
        both = [(7, "PathOfExile.exe", os.path.join(NEW, "PathOfExile.exe")),
                (8, "PathOfExile.exe", os.path.join(OLD, "PathOfExile.exe"))]
        self.src.procs = both
        self.run_ticks(0, 300)
        self.src.procs = both[1:]           # Ziel beendet, Quelle läuft weiter
        self.run_ticks(305, 600)
        old, new = self.db.game_by_key("folder:old"), self.db.game_by_key("folder:new")
        self.db.merge_games(old["id"], new["id"])
        self.tr.rekey("folder:old", "folder:new")
        self.run_ticks(605, 900)
        self.src.procs = []
        self.tr.tick(905)
        got = [(s["start"], s["end"]) for s in self.db.game_sessions(new["id"])]
        self.assertEqual(got, [(0, 905)])

    def test_nur_dieses_programm_gilt_auch_fuer_alten_ort(self):
        old = self.db.get_or_create_game("folder:old", "A", "ggg")
        new = self.db.get_or_create_game("folder:new", "B", "ggg")
        self.db.set_only_exe(new["id"], "PathOfExile.exe")
        self.db.merge_games(old["id"], new["id"])
        self.src.procs = [(1, "Launcher.exe", os.path.join(OLD, "Launcher.exe"))]
        self.run_ticks(0, 300)
        self.assertEqual(self.db.open_sessions(), [])


class IgnorierlisteTest(Basis):
    def test_ganze_dateinamen_und_wortteile(self):
        j = lambda *p: os.path.join(GAMES, *p)  # noqa: E731
        self.assertTrue(is_ignored_exe(j("Steam", "steam.exe")))
        self.assertFalse(is_ignored_exe(j("Dreamsteam", "Dreamsteam.exe")))
        self.assertTrue(is_ignored_exe(j("X", "unins000.exe")))
        self.assertTrue(is_ignored_exe(j("X", "UnityCrashHandler64.exe")))
        self.assertFalse(is_ignored_exe(j("X", "vgc.exe.bak")))

    def test_gewaehltes_programm_wird_nie_ignoriert(self):
        """Heißt das eigentliche Spiel z. B. „…Setup…“, zählt es trotzdem, wenn der Nutzer es gewählt hat."""
        self.src.procs = [(1, "MapSetup.exe", os.path.join(TOOL, "MapSetup.exe"))]
        self.run_ticks(0, 300)
        self.assertEqual(self.db.open_sessions(), [])
        game = self.db.get_or_create_game("folder:tool", "Werkzeug", "custom")
        self.db.set_only_exe(game["id"], "MapSetup.exe")
        self.run_ticks(305, 600)
        self.assertEqual(len(self.db.open_sessions()), 1)


class FarbenTest(unittest.TestCase):
    def test_sql_und_python_gleich(self):
        with tempfile.TemporaryDirectory() as tmp:
            db = Database(Path(tmp) / "f.db")
            demo.fill(db)
            self.assertEqual(stats.color_slots_db(db), stats.color_slots(db.all_sessions()))
            db.close()


class SicherungTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db = Database(Path(self.tmp.name) / "novatally.db")

    def tearDown(self):
        self.db.close()
        self.tmp.cleanup()

    def test_sicherung_ist_vollstaendige_datenbank(self):
        self.assertIsNone(backup.run_if_due(self.db))  # leer: nichts zu sichern
        demo.fill(self.db)
        path = backup.run_if_due(self.db)
        self.assertTrue(path and os.path.isfile(path))
        con = sqlite3.connect(path)
        self.assertEqual(con.execute("SELECT COUNT(*) FROM sessions").fetchone()[0], self.db.session_count())
        con.close()
        self.assertFalse(backup.due(self.db))  # heute schon gesichert
        self.assertTrue(backup.due(self.db, now=time.time() + 86400))
        self.assertIsNone(backup.run_if_due(self.db))

    def test_alte_sicherungen_werden_aufgeraeumt(self):
        demo.fill(self.db)
        base = time.time() - 30 * 86400
        for i in range(20):
            backup.make_backup(self.db, now=base + i * 86400, keep=5)
        items = backup.list_backups(self.db)
        self.assertEqual(len(items), 5)
        self.assertAlmostEqual(items[0]["time"], base + 19 * 86400, delta=1)
        self.assertTrue(all(b["reason"] == "" for b in items))
        # Zwei Sicherungen in derselben Sekunde überschreiben sich nicht
        a = backup.make_backup(self.db, "manuell", now=base, keep=50)
        b = backup.make_backup(self.db, "manuell", now=base, keep=50)
        self.assertNotEqual(a, b)

    def test_viele_zusammenfuehrungen_verdraengen_keine_taeglichen(self):
        demo.fill(self.db)
        base = time.time() - 30 * 86400
        for i in range(3):
            backup.make_backup(self.db, now=base + i * 86400, keep=5)
        for i in range(20):
            backup.make_backup(self.db, "vor-zusammenfuehren", now=base + 10 * 86400 + i, keep=5)
        items = backup.list_backups(self.db)
        self.assertEqual(sum(b["reason"] == "" for b in items), 3)
        self.assertEqual(sum(b["reason"] == "vor-zusammenfuehren" for b in items), 5)


class DatenpflegeApiTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db = Database(Path(self.tmp.name) / "novatally.db")
        demo.fill(self.db)
        with socket.socket() as s:
            s.bind(("127.0.0.1", 0))
            self.port = s.getsockname()[1]
        self.ctx = AppContext(self.db, None, self.tmp.name)
        self.srv = start_server(self.ctx, self.port)

    def tearDown(self):
        self.srv.shutdown()
        self.srv.server_close()
        self.db.close()
        self.tmp.cleanup()

    def req(self, path, body=None):
        data = json.dumps(body).encode() if body is not None else None
        r = urllib.request.Request(f"http://127.0.0.1:{self.port}{path}", data=data,
                                   headers={"X-NovaTally": "1", "Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(r, timeout=10) as resp:
                return resp.status, json.loads(resp.read())
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read() or b"null")

    def test_sitzung_nachtragen_und_bearbeiten(self):
        gid = self.db.games()[0]["id"]
        end = int(time.time()) - 10 * 86400
        status, data = self.req("/api/session/add", {"game_id": gid, "start": end - 3600, "end": end})
        if status == 409:  # Demo-Daten haben dort zufällig schon eine Sitzung – einen anderen Tag nehmen
            end -= 400 * 86400
            status, data = self.req("/api/session/add", {"game_id": gid, "start": end - 3600, "end": end})
        self.assertEqual(status, 200, data)
        sid = data["id"]
        self.assertEqual(self.db.session(sid)["end"] - self.db.session(sid)["start"], 3600)

        # Überschneidung mit sich selbst ist beim Bearbeiten erlaubt, mit einer anderen nicht
        self.assertEqual(self.req(f"/api/session/{sid}/edit", {"start": end - 1800, "end": end})[0], 200)
        self.assertEqual(self.db.session(sid)["start"], end - 1800)
        self.assertEqual(self.req("/api/session/add", {"game_id": gid, "start": end - 600, "end": end + 60})[0], 409)

        for bad in ({"start": end, "end": end - 60},                       # Ende vor Start
                    {"start": end - 30, "end": end},                       # unter 1 Minute
                    {"start": end - 3 * 86400, "end": end},                # über 48 Stunden
                    {"start": int(time.time()), "end": int(time.time()) + 7200},  # Zukunft
                    {"start": "gestern", "end": end},
                    {"start": True, "end": end}):
            self.assertEqual(self.req(f"/api/session/{sid}/edit", bad)[0], 400, bad)
        self.assertEqual(self.req("/api/session/999999/edit", {"start": end - 600, "end": end})[0], 404)
        self.assertEqual(self.req("/api/session/add", {"game_id": 999999, "start": end - 600, "end": end})[0], 404)

    def test_laufende_sitzung_nicht_bearbeiten(self):
        demo.start_running(self.db)
        sid = self.db.open_sessions()[0]["id"]
        now = int(time.time())
        self.assertEqual(self.req(f"/api/session/{sid}/edit", {"start": now - 600, "end": now})[0], 409)

    def test_zusammenfuehren_legt_vorher_sicherung_an(self):
        a, b = self.db.games()[:2]
        n_a = len(self.db.game_sessions(a["id"]))
        n_b = len(self.db.game_sessions(b["id"]))
        status, data = self.req(f"/api/game/{a['id']}/merge", {"into": b["id"]})
        self.assertEqual(status, 200, data)
        self.assertEqual(data["id"], b["id"])
        self.assertLessEqual(len(self.db.game_sessions(b["id"])), n_a + n_b)
        self.assertNotIn(a["id"], [g["id"] for g in self.req("/api/games")[1]])
        names = [x["name"] for x in backup.list_backups(self.db)]
        self.assertTrue(any("vor-zusammenfuehren" in n for n in names), names)
        self.assertEqual(self.req(f"/api/game/{a['id']}/merge", {"into": b["id"]})[0], 404)
        self.assertEqual(self.req(f"/api/game/{b['id']}/merge", {"into": b["id"]})[0], 400)
        self.assertEqual(self.req(f"/api/game/{b['id']}/merge", {"into": "x"})[0], 404)

    def test_sicherung_per_knopf(self):
        status, data = self.req("/api/backup", {})
        self.assertEqual(status, 200)
        self.assertTrue(os.path.isfile(data["path"]))
        self.assertEqual(data["backup"]["count"], 1)
        _, settings = self.req("/api/settings")
        self.assertEqual(settings["backup"]["count"], 1)
        self.assertIsNotNone(settings["backup"]["last"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
