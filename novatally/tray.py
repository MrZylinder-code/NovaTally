"""Tray-Symbol (pystray + Pillow). Läuft in einem eigenen Thread.

Die Textfunktionen oben (Tooltip, Pausen-Erinnerung) brauchen weder pystray noch Pillow und sind überall testbar.
"""

import logging
import threading
import time

log = logging.getLogger(__name__)

TOOLTIP_MAX = 127      # Windows: szTip hat 128 UTF-16-Zeichen inklusive Nullzeichen
UPDATE_SECONDS = 30    # so oft werden Tooltip und Pausen-Erinnerung aktualisiert
BREAK_CHOICES = (0, 1, 2, 3, 4)  # Pausen-Erinnerung nach so vielen Stunden am Stück (0: aus)


def fmt_duration(seconds):
    """Kurze Dauer für Tooltip und Hinweise: „< 1 min“, „12 min“, „1 h 12 min“, „2 h“."""
    minutes = int(max(0, seconds) // 60)
    if minutes < 1:
        return "< 1 min"
    h, m = divmod(minutes, 60)
    if not h:
        return f"{m} min"
    return f"{h} h {m} min" if m else f"{h} h"


def _utf16_len(text):
    return len(text.encode("utf-16-le")) // 2


def _fit(prefix, name, suffix, limit=TOOLTIP_MAX):
    """prefix + name + suffix, notfalls mit gekürztem Namen („…“), höchstens limit UTF-16-Zeichen."""
    text = prefix + name + suffix
    if _utf16_len(text) <= limit:
        return text
    room = limit - _utf16_len(prefix + suffix) - 1  # 1 für „…“
    cut = ""
    for ch in name:
        if _utf16_len(cut + ch) > room:
            break
        cut += ch
    return (prefix + cut.rstrip() + "…" + suffix)[:limit]


def tooltip_text(running, paused=False, now=None, show_game=True):
    """Tooltip am Tray-Symbol.

    running: laufende Sitzungen (dicts mit name und start). Bei mehreren zählt die längste, die übrigen als „+n“.
    """
    if paused:
        return "NovaTally – pausiert"
    if not running or not show_game:
        return "NovaTally – Tracking aktiv"
    now = time.time() if now is None else now
    first = min(running, key=lambda s: (s["start"], str(s.get("name") or "")))
    more = f" +{len(running) - 1}" if len(running) > 1 else ""
    suffix = f" ({fmt_duration(now - first['start'])}){more}"
    return _fit("NovaTally – ", str(first.get("name") or "Spiel"), suffix)


def draw_icon(paused=False, size=64):
    """Symbol mit Pillow zeichnen: abgerundetes Quadrat mit Play-Zeichen (pausiert: grau mit Pause-Balken)."""
    from PIL import Image, ImageDraw

    s = size * 4  # überabtasten, dann verkleinern -> glatte Kanten
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    top, bottom = ((110, 110, 118), (70, 70, 78)) if paused else ((57, 135, 229), (98, 80, 214))
    grad = Image.new("RGBA", (s, s))
    gd = ImageDraw.Draw(grad)
    for y in range(s):
        t = y / (s - 1)
        gd.line([(0, y), (s, y)], fill=tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,))
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([s * 0.04, s * 0.04, s * 0.96, s * 0.96], radius=s * 0.22, fill=255)
    img.paste(grad, (0, 0), mask)
    white = (255, 255, 255, 255)
    # Ring
    d.ellipse([s * 0.2, s * 0.2, s * 0.8, s * 0.8], outline=white, width=int(s * 0.07))
    if paused:
        d.rectangle([s * 0.40, s * 0.37, s * 0.46, s * 0.63], fill=white)
        d.rectangle([s * 0.54, s * 0.37, s * 0.60, s * 0.63], fill=white)
    else:
        d.polygon([(s * 0.43, s * 0.36), (s * 0.43, s * 0.64), (s * 0.65, s * 0.50)], fill=white)
    return img.resize((size, size), Image.LANCZOS)


class Tray:
    def __init__(self, db, open_window, on_quit):
        import pystray  # ImportError wird von der App abgefangen

        self.pystray = pystray
        self.db = db
        self.open_window = open_window
        self.on_quit = on_quit
        self.icon = pystray.Icon(
            "NovaTally",
            icon=draw_icon(self._paused()),
            title=self._title(),
            menu=pystray.Menu(
                pystray.MenuItem("NovaTally öffnen", self._open, default=True),
                pystray.MenuItem("Tracking pausieren", self._toggle_pause, checked=lambda item: self._paused()),
                pystray.Menu.SEPARATOR,
                pystray.MenuItem("Beenden", self._quit),
            ),
        )
        self._stop = threading.Event()

    def _paused(self):
        return bool(self.db.get_setting("paused", False))

    def _title(self, now=None):
        paused = self._paused()
        running = [] if paused else self.db.open_sessions()
        return tooltip_text(running, paused, now, bool(self.db.get_setting("tray_show_game", True)))

    def _open(self, icon=None, item=None):
        self.open_window()

    def _toggle_pause(self, icon=None, item=None):
        self.db.set_setting("paused", not self._paused())
        self.refresh()

    def refresh(self):
        try:
            self.icon.icon = draw_icon(self._paused())
            self.icon.title = self._title()
            self.icon.update_menu()
        except Exception:  # noqa: BLE001
            log.exception("Tray-Symbol konnte nicht aktualisiert werden")

    def tick(self, now=None):
        """Regelmäßig (alle UPDATE_SECONDS): Tooltip mit laufendem Spiel aktualisieren."""
        title = self._title(now)
        if title != self.icon.title:
            self.icon.title = title

    def _loop(self):
        while not self._stop.wait(UPDATE_SECONDS):
            try:
                self.tick()
            except Exception:  # noqa: BLE001 – der Tooltip darf das Tray-Symbol nie lahmlegen
                log.exception("Tray-Aktualisierung fehlgeschlagen")

    def notify(self, text):
        """Kurze Windows-Benachrichtigung am Tray-Symbol."""
        try:
            self.icon.notify(text, "NovaTally")
        except Exception:  # noqa: BLE001 – nicht jedes System kann das
            log.info("Hinweis: %s", text)

    def _quit(self, icon=None, item=None):
        self._stop.set()
        self.on_quit()
        self.icon.stop()

    def stop(self):
        self._stop.set()
        self.icon.stop()

    def run(self):
        threading.Thread(target=self._loop, name="TrayUpdate", daemon=True).start()
        self.icon.run()
