"""Tests für das Komfort-Paket (1.8.0): Tray-Tooltip, Pausen-Erinnerung, Wochenrückblick, Steam-Spielzeit."""

import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from novatally import tray  # noqa: E402
from novatally.db import Database  # noqa: E402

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


if __name__ == "__main__":
    unittest.main()
