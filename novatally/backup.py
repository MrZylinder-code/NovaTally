"""Automatische Sicherungen der Datenbank.

Einmal am Tag (und vor riskanten Aktionen wie dem Zusammenführen von Spielen) legt NovaTally eine Kopie von
novatally.db im Ordner `backups` neben der Datenbank an. Je Anlass (täglich, manuell, vor dem Zusammenführen …)
bleiben die neuesten KEEP Sicherungen erhalten – viele Zusammenführungen hintereinander verdrängen so nie die
täglichen Sicherungen.
Bilder (Ordner `art`) werden nicht gesichert – sie lassen sich jederzeit neu laden bzw. auswählen.
"""

import logging
import os
import re
import threading
import time
from datetime import datetime

log = logging.getLogger(__name__)

KEEP = 14
CHECK_SECONDS = 3600          # so oft prüft der Hintergrund-Thread, ob die tägliche Sicherung fällig ist
FIRST_DELAY_SECONDS = 120     # nach dem Start erst etwas warten (Windows-Start nicht ausbremsen)
NAME_RE = re.compile(r"^novatally-(\d{8})-(\d{6})(?:-([a-z][a-z0-9-]*?))?(?:-\d+)?\.db$")


def backup_dir(db):
    return os.path.join(os.path.dirname(os.path.abspath(db.path)), "backups")


def list_backups(db):
    """Sicherungen, neueste zuerst: [{"name", "path", "time", "size", "reason"}]."""
    folder = backup_dir(db)
    try:
        names = os.listdir(folder)
    except OSError:
        return []
    out = []
    for name in names:
        m = NAME_RE.match(name)
        if not m:
            continue
        path = os.path.join(folder, name)
        try:
            size = os.path.getsize(path)
            stamp = datetime.strptime(m.group(1) + m.group(2), "%Y%m%d%H%M%S").timestamp()
        except (OSError, ValueError):
            continue
        out.append({"name": name, "path": path, "time": stamp, "size": size, "reason": m.group(3) or ""})
    out.sort(key=lambda b: (b["time"], b["name"]), reverse=True)
    return out


def make_backup(db, reason="", now=None, keep=KEEP):
    """Sicherung jetzt anlegen und alte aufräumen. Gibt den Pfad der neuen Sicherung zurück."""
    now = time.time() if now is None else now
    folder = backup_dir(db)
    os.makedirs(folder, exist_ok=True)
    suffix = ("-" + re.sub(r"[^a-z0-9-]", "", reason.lower())) if reason else ""
    stamp = datetime.fromtimestamp(now).strftime("%Y%m%d-%H%M%S")
    path = os.path.join(folder, f"novatally-{stamp}{suffix}.db")
    n = 1
    while os.path.exists(path):  # zwei Sicherungen in derselben Sekunde
        n += 1
        path = os.path.join(folder, f"novatally-{stamp}{suffix}-{n}.db")
    db.backup_to(path)
    db.set_setting("last_backup", int(now))
    prune(db, keep)
    log.info("Sicherung angelegt: %s", path)
    return path


def prune(db, keep=KEEP):
    """Je Anlass nur die neuesten `keep` Sicherungen behalten."""
    count = {}
    for old in list_backups(db):
        count[old["reason"]] = count.get(old["reason"], 0) + 1
        if count[old["reason"]] <= keep:
            continue
        try:
            os.remove(old["path"])
        except OSError:
            log.warning("Alte Sicherung konnte nicht gelöscht werden: %s", old["path"])


def due(db, now=None):
    """Ist heute (lokale Zeit) noch keine Sicherung angelegt worden?"""
    now = time.time() if now is None else now
    last = db.get_setting("last_backup")
    if not last:
        return True
    return datetime.fromtimestamp(last).date() != datetime.fromtimestamp(now).date()


def run_if_due(db, now=None):
    if not due(db, now):
        return None
    if db.session_count() == 0:
        return None  # noch nichts zu sichern
    return make_backup(db, now=now)


def start_daily(db, stop_event):
    """Hintergrund-Thread: prüft stündlich, ob die tägliche Sicherung fällig ist."""
    def run():
        wait = FIRST_DELAY_SECONDS
        while not stop_event.wait(wait):
            try:
                run_if_due(db)
            except Exception:  # noqa: BLE001 – eine fehlgeschlagene Sicherung darf nichts anderes stören
                log.exception("Sicherung fehlgeschlagen")
            wait = CHECK_SECONDS

    t = threading.Thread(target=run, name="Sicherung", daemon=True)
    t.start()
    return t
