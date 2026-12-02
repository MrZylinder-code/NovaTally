"""Tests für das Komfort-Paket (1.8.0): Tray-Tooltip, Pausen-Erinnerung, Wochenrückblick, Steam-Spielzeit."""

import json
import socket
import sys
import tempfile
import types
import unittest
import urllib.error
import urllib.request
from datetime import datetime
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

import os  # noqa: E402
import sqlite3  # noqa: E402

from novatally import library, stats, tray  # noqa: E402
from novatally.db import Database  # noqa: E402
from novatally.server import AppContext, start_server  # noqa: E402

NOW = 1_800_000_000


def fake_pystray():
    """Ersatz für pystray, damit die Tray-Klasse auch ohne Windows-Pakete testbar ist."""
    class Icon:
        def __init__(self, name, icon=None, title="", menu=None):
            self.title, self.icon, self.menu = title, icon, menu
            self.notes = []

        def notify(self, text, title=None):
            self.notes.append(text)

        def update_menu(self):
            pass

        def stop(self):
            pass

        def run(self):
            pass

    class Menu:
        SEPARATOR = object()

        def __init__(self, *items):
            self.items = items

    return types.SimpleNamespace(Icon=Icon, Menu=Menu, MenuItem=lambda *a, **k: (a, k))


class TooltipTest(unittest.TestCase):
    def test_kein_spiel(self):
        self.assertEqual(tray.tooltip_text([], now=NOW), "NovaTally – Tracking aktiv")

    def test_ein_spiel(self):
        run = [{"name": "Path of Exile", "start": NOW - (72 * 60 + 30)}]
        self.assertEqual(tray.tooltip_text(run, now=NOW), "NovaTally – Path of Exile (1 h 12 min)")

    def test_kurze_und_volle_stunden(self):
        self.assertEqual(tray.tooltip_text([{"name": "A", "start": NOW - 20}], now=NOW), "NovaTally – A (< 1 min)")
        self.assertEqual(tray.tooltip_text([{"name": "A", "start": NOW - 12 * 60}], now=NOW), "NovaTally – A (12 min)")
        self.assertEqual(tray.tooltip_text([{"name": "A", "start": NOW - 7200}], now=NOW), "NovaTally – A (2 h)")

    def test_zwei_spiele_laengstes_plus_eins(self):
        run = [{"name": "Kurz", "start": NOW - 600}, {"name": "Lang", "start": NOW - 3600}]
        self.assertEqual(tray.tooltip_text(run, now=NOW), "NovaTally – Lang (1 h) +1")
        run.append({"name": "Dritt", "start": NOW - 60})
        self.assertEqual(tray.tooltip_text(run, now=NOW), "NovaTally – Lang (1 h) +2")

    def test_pausiert(self):
        run = [{"name": "Path of Exile", "start": NOW - 600}]
        self.assertEqual(tray.tooltip_text(run, paused=True, now=NOW), "NovaTally – pausiert")

    def test_abgeschaltet(self):
        run = [{"name": "Path of Exile", "start": NOW - 600}]
        self.assertEqual(tray.tooltip_text(run, now=NOW, show_game=False), "NovaTally – Tracking aktiv")

    def test_ueberlanger_name_wird_gekuerzt(self):
        run = [{"name": "Sehr langer Spielname " * 10, "start": NOW - 3720}, {"name": "B", "start": NOW}]
        text = tray.tooltip_text(run, now=NOW)
        self.assertLessEqual(len(text), tray.TOOLTIP_MAX)
        self.assertTrue(text.startswith("NovaTally – Sehr langer Spielname"))
        self.assertTrue(text.endswith("… (1 h 2 min) +1"), text)

    def test_ueberlanger_name_mit_emoji_zaehlt_utf16(self):
        # Zeichen außerhalb der BMP belegen unter Windows zwei UTF-16-Einheiten
        text = tray.tooltip_text([{"name": "🎮" * 200, "start": NOW - 60}], now=NOW)
        self.assertLessEqual(len(text.encode("utf-16-le")) // 2, tray.TOOLTIP_MAX)
        self.assertTrue(text.endswith("… (1 min)"))


class TrayKlasseTest(unittest.TestCase):
    """Die Tray-Klasse mit einem Ersatz für pystray: Tooltip wird aktualisiert."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db = Database(Path(self.tmp.name) / "t.db")
        patches = [mock.patch.dict(sys.modules, {"pystray": fake_pystray()}),
                   mock.patch.object(tray, "draw_icon", lambda *a, **k: None)]
        for p in patches:
            p.start()
            self.addCleanup(p.stop)
        self.t = tray.Tray(self.db, lambda: None, lambda: None)

    def tearDown(self):
        self.db.close()
        self.tmp.cleanup()

    def test_tooltip_folgt_dem_laufenden_spiel(self):
        self.assertEqual(self.t.icon.title, "NovaTally – Tracking aktiv")
        g = self.db.get_or_create_game("steam:1", "Path of Exile", "steam", "1")
        self.db.start_session(g["id"], NOW - 4320)
        self.t.tick(NOW)
        self.assertEqual(self.t.icon.title, "NovaTally – Path of Exile (1 h 12 min)")
        self.db.set_setting("tray_show_game", False)
        self.t.tick(NOW)
        self.assertEqual(self.t.icon.title, "NovaTally – Tracking aktiv")
        self.db.set_setting("paused", True)
        self.t.tick(NOW)
        self.assertEqual(self.t.icon.title, "NovaTally – pausiert")

    def test_pausen_erinnerung_einmal_pro_sitzung(self):
        g = self.db.get_or_create_game("steam:1", "Path of Exile", "steam", "1")
        sid = self.db.start_session(g["id"], NOW - 3 * 3600)
        self.t.tick(NOW)
        self.assertEqual(self.t.icon.notes, [], "Standard: aus")
        self.db.set_setting("break_reminder_hours", 2)
        for i in range(5):  # viele Ticks – nur eine Benachrichtigung
            self.t.tick(NOW + i * 30)
        self.assertEqual(self.t.icon.notes, ["Du spielst „Path of Exile“ seit 3 h. Zeit für eine kurze Pause?"])
        self.db.end_session(sid, NOW + 200)
        self.t.tick(NOW + 230)
        self.db.start_session(g["id"], NOW + 300)  # neue Sitzung: erst nach 2 h wieder
        self.t.tick(NOW + 300 + 7199)
        self.assertEqual(len(self.t.icon.notes), 1)
        self.t.tick(NOW + 300 + 7200)
        self.assertEqual(len(self.t.icon.notes), 2)

    def test_pausiert_keine_erinnerung(self):
        g = self.db.get_or_create_game("steam:1", "Path of Exile", "steam", "1")
        self.db.start_session(g["id"], NOW - 5 * 3600)
        self.db.set_setting("break_reminder_hours", 1)
        self.db.set_setting("paused", True)
        self.t.tick(NOW)
        self.assertEqual(self.t.icon.notes, [])


class PausenErinnerungTest(unittest.TestCase):
    def test_ausloeselogik(self):
        self.assertFalse(tray.break_due(10 * 3600, 0, False))          # aus
        self.assertFalse(tray.break_due(2 * 3600 - 1, 2, False))       # knapp darunter
        self.assertTrue(tray.break_due(2 * 3600, 2, False))            # Schwelle erreicht
        self.assertFalse(tray.break_due(5 * 3600, 2, True))            # schon erinnert

    def test_einstellung_wird_geprueft(self):
        self.assertEqual(tray.break_hours(None), 0)
        self.assertEqual(tray.break_hours(True), 0)
        self.assertEqual(tray.break_hours(7), 0)
        self.assertEqual(tray.break_hours("2"), 0)
        self.assertEqual(tray.break_hours(3), 3)

    def test_einmal_pro_sitzung_und_schwelle(self):
        r = tray.BreakReminder()
        run = [{"id": 1, "name": "A", "start": NOW - 3600}]
        self.assertEqual(len(r.check(run, 1, NOW)), 1)
        self.assertEqual(r.check(run, 1, NOW + 30), [])
        self.assertEqual(r.check(run, 1, NOW + 3600), [])               # auch nach 2 h nicht erneut
        self.assertEqual(len(r.check(run, 2, NOW + 3600)), 1)           # neue Schwelle: einmal
        self.assertEqual(r.check(run, 2, NOW + 3700), [])

    def test_mehrere_spiele_und_vergessen(self):
        r = tray.BreakReminder()
        run = [{"id": 1, "name": "A", "start": NOW - 4000}, {"id": 2, "name": "B", "start": NOW - 100}]
        self.assertEqual(r.check(run, 1, NOW), ["Du spielst „A“ seit 1 h 6 min. Zeit für eine kurze Pause?"])
        self.assertEqual(len(r.check(run, 1, NOW + 3500)), 1)           # jetzt auch B
        r.check([], 1, NOW + 3600)                                      # beide beendet
        self.assertEqual(r.done, set())

    def test_langer_name_passt_in_die_benachrichtigung(self):
        text = tray.break_text("X" * 400, 3600)
        self.assertLessEqual(len(text), tray.NOTIFY_MAX)
        self.assertTrue(text.endswith("…“ seit 1 h. Zeit für eine kurze Pause?"))


class ApiBasis(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db = Database(Path(self.tmp.name) / "novatally.db")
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


class KomfortEinstellungenApiTest(ApiBasis):
    def test_pausen_erinnerung_speichern_und_lesen(self):
        status, st = self.req("/api/settings")
        self.assertEqual(status, 200)
        self.assertEqual(st["break_reminder_hours"], 0)  # Standard: aus
        self.assertTrue(st["tray_show_game"])           # Standard: an
        status, st = self.req("/api/settings", {"break_reminder_hours": 2})
        self.assertEqual((status, st["break_reminder_hours"]), (200, 2))
        self.assertEqual(self.req("/api/settings")[1]["break_reminder_hours"], 2)
        self.assertEqual(self.db.get_setting("break_reminder_hours"), 2)
        for bad in (5, -1, 1.5, "2", True, None):
            self.assertEqual(self.req("/api/settings", {"break_reminder_hours": bad})[0], 400, bad)
        self.assertEqual(self.req("/api/settings")[1]["break_reminder_hours"], 2)
        self.assertEqual(self.req("/api/settings", {"break_reminder_hours": 0})[1]["break_reminder_hours"], 0)

    def test_tray_spiel_abschalten_meldet_aenderung(self):
        calls = []
        self.ctx.on_change = lambda: calls.append(1)
        status, st = self.req("/api/settings", {"tray_show_game": False})
        self.assertEqual((status, st["tray_show_game"]), (200, False))
        self.assertEqual(calls, [1])


def ts(y, mo, d, h=0, mi=0):
    return datetime(y, mo, d, h, mi).timestamp()


class WochenrueckblickTest(unittest.TestCase):
    # „Heute“ ist Mittwoch, 02.12.2026 – Rückblick auf Mo 23.11. bis So 29.11.
    NOW = ts(2026, 12, 2, 12)

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db = Database(Path(self.tmp.name) / "t.db")
        self.ids = {n: self.db.get_or_create_game(f"steam:{i}", n, "steam", str(i))["id"]
                    for i, n in enumerate(["A", "B", "C", "D"], start=1)}

    def tearDown(self):
        self.db.close()
        self.tmp.cleanup()

    def add(self, name, start, end):
        self.db.add_session(self.ids[name], start, end)

    def test_wochengrenzen_und_mitternacht(self):
        self.add("A", ts(2026, 11, 22, 22), ts(2026, 11, 22, 23))      # So davor -> Woche davor
        self.add("A", ts(2026, 11, 23, 0), ts(2026, 11, 23, 1))        # Mo 00:00 -> gehört dazu
        self.add("B", ts(2026, 11, 29, 23), ts(2026, 11, 30, 1))       # So 23 Uhr bis Mo 1 Uhr: nur 1 h
        self.add("C", ts(2026, 11, 30, 18), ts(2026, 11, 30, 22))      # diese Woche -> nicht dabei
        w = stats.weekly_review(self.db, self.NOW)
        self.assertEqual((w["week"], w["end"]), ("2026-11-23", "2026-11-29"))
        self.assertEqual(w["total"], 2 * 3600)
        self.assertEqual(w["previous"], 3600)
        self.assertEqual(w["days"], [3600, 0, 0, 0, 0, 0, 3600])
        self.assertEqual(w["active_days"], 2)
        self.assertEqual([g["name"] for g in w["top"]], ["A", "B"])

    def test_am_montag_frueh_ist_es_schon_die_neue_woche(self):
        self.add("A", ts(2026, 11, 25, 18), ts(2026, 11, 25, 20))
        w = stats.weekly_review(self.db, ts(2026, 11, 30, 0, 5))
        self.assertEqual(w["week"], "2026-11-23")
        self.assertEqual(w["total"], 7200)
        w = stats.weekly_review(self.db, ts(2026, 11, 29, 23, 55))   # Sonntagabend: noch die Woche davor
        self.assertEqual(w["week"], "2026-11-16")

    def test_top_drei_absteigend(self):
        for name, hours in (("A", 1), ("B", 3), ("C", 2), ("D", 0.5)):
            self.add(name, ts(2026, 11, 24, 10), ts(2026, 11, 24, 10) + hours * 3600)
        w = stats.weekly_review(self.db, self.NOW)
        self.assertEqual([(g["name"], g["seconds"]) for g in w["top"]], [("B", 10800), ("C", 7200), ("A", 3600)])
        self.assertEqual(w["games"], 4)

    def test_leere_woche(self):
        self.add("A", ts(2026, 11, 18, 10), ts(2026, 11, 18, 12))      # nur die Woche davor
        w = stats.weekly_review(self.db, self.NOW)
        self.assertEqual((w["total"], w["top"], w["active_days"]), (0, [], 0))
        self.assertEqual(w["previous"], 7200)
        self.assertFalse(stats.weekly_due(w, None))                     # leere Woche: kein Rückblick

    def test_schon_gesehen(self):
        self.add("A", ts(2026, 11, 24, 10), ts(2026, 11, 24, 12))
        w = stats.weekly_review(self.db, self.NOW)
        self.assertTrue(stats.weekly_due(w, None))
        self.assertTrue(stats.weekly_due(w, "2026-11-16"))              # letzte Woche gesehen
        self.assertFalse(stats.weekly_due(w, "2026-11-23"))             # diese gesehen
        self.assertFalse(stats.weekly_due(w, "2026-11-23", enabled=False) or stats.weekly_due(w, None, False))


class WochenrueckblickApiTest(ApiBasis):
    def test_einmal_pro_woche_und_abschaltbar(self):
        g = self.db.get_or_create_game("steam:1", "A", "steam", "1")
        status, w = self.req("/api/weekly")
        self.assertEqual(status, 200)
        self.assertFalse(w["due"])                                       # noch nichts gespielt
        start = int(datetime.fromisoformat(w["week"]).timestamp()) + 2 * 86400 + 10 * 3600
        self.db.add_session(g["id"], start, start + 5400)
        w = self.req("/api/weekly")[1]
        self.assertTrue(w["due"])
        self.assertEqual((w["total"], w["top"][0]["name"]), (5400, "A"))
        self.assertEqual(self.req("/api/weekly/seen", {"week": "quatsch"})[0], 400)
        self.assertEqual(self.req("/api/weekly/seen", {"week": w["week"]})[0], 200)
        self.assertEqual(self.db.get_setting("last_weekly_seen"), w["week"])
        self.assertFalse(self.req("/api/weekly")[1]["due"])
        self.req("/api/weekly/seen", {"week": "2000-01-03"})             # nie zurückdrehen
        self.assertEqual(self.db.get_setting("last_weekly_seen"), w["week"])
        self.db.set_setting("last_weekly_seen", None)
        self.assertEqual(self.req("/api/settings", {"weekly_review": False})[1]["weekly_review"], False)
        w = self.req("/api/weekly")[1]
        self.assertEqual((w["enabled"], w["due"]), (False, False))


LOCALCONFIG = """"UserLocalConfigStore"
{
	"Software" { "Valve" { "Steam" {
		"apps"
		{
			"730" { "LastPlayed" "1700000000" "Playtime" "600" "Playtime2wks" "60" "cloud" { "quota" "1" } }
			"440" { "playtime" "30" }
			"228980" { "Playtime" "999" }
			"20" { "Playtime" "0" }
		}
	} } }
}
"""


class SteamSpielzeitTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.steam = Path(self.tmp.name) / "Steam"

    def tearDown(self):
        self.tmp.cleanup()

    def write(self, account, text, mtime):
        f = self.steam / "userdata" / account / "config" / "localconfig.vdf"
        f.parent.mkdir(parents=True)
        f.write_text(text, encoding="utf-8")
        os.utime(f, (mtime, mtime))

    def test_verschachtelt_und_gross_klein(self):
        self.write("111", LOCALCONFIG, NOW)
        self.assertEqual(library.steam_playtimes(str(self.steam)), {"730": 600, "440": 30, "228980": 999})

    def test_fehlende_datei(self):
        self.assertIsNone(library.steam_playtimes(str(self.steam)))

    def test_neuestes_konto_zaehlt(self):
        self.write("111", LOCALCONFIG, NOW - 1000)
        self.write("222", '"UserLocalConfigStore" { "software" { "valve" { "steam" { "Apps" { "570" { "Playtime" "5" } } } } } }', NOW)
        self.assertEqual(library.steam_playtimes(str(self.steam)), {"570": 5})

    def test_kaputte_datei_wirft_nicht(self):
        self.assertEqual(library.steam_app_playtimes(library.parse_vdf('"a" { "apps" { "1" { "Playtime" "x" ')), {})


class VorherGespieltTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db = Database(Path(self.tmp.name) / "t.db")

    def tearDown(self):
        self.db.close()
        self.tmp.cleanup()

    def test_keine_doppelzaehlung(self):
        g = self.db.get_or_create_game("steam:730", "CS2", "steam", "730")
        self.db.add_session(g["id"], NOW - 7200, NOW - 3600)       # 1 h von NovaTally gezählt
        r = self.db.import_prior_times("steam", {"steam:730": 600 * 60, "steam:440": 1800}, NOW)
        self.assertEqual((r["stored"], r["known"]), (2, 1))
        self.assertEqual(self.db.prior_detail(g["id"])["seconds"], 9 * 3600)   # 10 h − 1 h
        self.db.add_session(g["id"], NOW - 3000, NOW - 1200)       # weiter gespielt, Steam zählt mit
        self.db.import_prior_times("steam", {"steam:730": 630 * 60}, NOW)  # wiederholt
        self.assertEqual(self.db.prior_detail(g["id"])["seconds"], 630 * 60 - 3600 - 1800)
        self.assertEqual(self.db.prior_info("steam")["count"], 1)  # ersetzt, nicht addiert
        self.db.import_prior_times("steam", {"steam:730": 60}, NOW)       # weniger als gezählt -> 0
        self.assertIsNone(self.db.prior_detail(g["id"]))
        # Statistik bleibt unverändert, Anzeige getrennt
        self.db.import_prior_times("steam", {"steam:730": 100 * 3600}, NOW)
        d = stats.game_detail(self.db, g["id"], now=NOW)
        self.assertEqual(d["seconds"], 3600 + 1800)
        self.assertEqual(next(x for x in stats.games_list(self.db, NOW) if x["id"] == g["id"])["prior"],
                         100 * 3600 - 5400)

    def test_zusammengefuehrte_steam_eintraege_ziehen_einmal_ab(self):
        a = self.db.get_or_create_game("steam:1", "Spiel (alt)", "steam", "1")
        b = self.db.get_or_create_game("steam:2", "Spiel", "steam", "2")
        self.db.add_session(b["id"], NOW - 50 * 3600, NOW)               # 50 h von NovaTally gezählt
        self.db.merge_games(a["id"], b["id"])
        self.db.import_prior_times("steam", {"steam:1": 80 * 3600, "steam:2": 30 * 3600}, NOW)
        self.assertEqual(self.db.prior_detail(b["id"])["seconds"], 60 * 3600)   # 110 h − 50 h

    def test_alte_datenbank(self):
        path = Path(self.tmp.name) / "alt.db"
        con = sqlite3.connect(path)
        con.executescript(
            "CREATE TABLE games (id INTEGER PRIMARY KEY, key TEXT UNIQUE NOT NULL, name TEXT NOT NULL, "
            "source TEXT NOT NULL DEFAULT '', appid TEXT, path TEXT, ignored INTEGER NOT NULL DEFAULT 0, created INTEGER NOT NULL);"
            "CREATE TABLE sessions (id INTEGER PRIMARY KEY, game_id INTEGER NOT NULL, start INTEGER NOT NULL, "
            "end INTEGER NOT NULL, open INTEGER NOT NULL DEFAULT 0);"
            "CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT);"
            "INSERT INTO games VALUES (1, 'steam:730', 'CS2', 'steam', '730', NULL, 0, 0);"
            "INSERT INTO sessions VALUES (1, 1, 1000, 4600, 0);"
            "INSERT INTO settings VALUES ('theme', '\"light\"');")
        con.commit()
        con.close()
        db = Database(path)
        try:
            self.assertEqual(db.get_setting("theme"), "light")
            self.assertEqual(db.game_seconds(1), 3600)
            db.import_prior_times("steam", {"steam:730": 7200}, NOW)
            self.assertEqual(db.prior_detail(1)["seconds"], 3600)
        finally:
            db.close()


class SteamApiTest(ApiBasis):
    def test_import_und_entfernen(self):
        steam = Path(self.tmp.name) / "Steam"
        self.ctx.steam_path = str(steam)
        self.assertEqual(self.req("/api/steam/import", {})[0], 404)   # keine Datei
        f = steam / "userdata" / "1" / "config" / "localconfig.vdf"
        f.parent.mkdir(parents=True)
        f.write_text(LOCALCONFIG, encoding="utf-8")
        status, r = self.req("/api/steam/import", {})
        self.assertEqual((status, r["stored"]), (200, 2))             # 228980 (Redistributables) fehlt
        self.assertEqual(self.req("/api/settings")[1]["steam_import"]["count"], 2)
        status, r = self.req("/api/steam/import/remove", {})
        self.assertEqual((status, r["removed"], r["steam_import"]["count"]), (200, 2, 0))


if __name__ == "__main__":
    unittest.main()
