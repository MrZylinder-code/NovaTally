"""Tests für das Komfort-Paket (1.8.0): Tray-Tooltip, Pausen-Erinnerung, Wochenrückblick, Steam-Spielzeit."""

import json
import socket
import sys
import tempfile
import types
import unittest
import urllib.error
import urllib.request
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from novatally import tray  # noqa: E402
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


if __name__ == "__main__":
    unittest.main()
