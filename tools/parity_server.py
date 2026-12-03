"""Python-Server von NovaTally 1.x für tools/parity.py – wie `NovaTally.pyw --headless`, aber mit fester Uhrzeit.

Baut den Start von `novatally.app.main` nach (Datenordner, Server, Demo-Daten bzw. Aufräumen der Datenbank), ohne
Tracker, Tray und Fenster – genau wie `NovaTally.Cli serve` auf der C#-Seite. Nur für den Vergleich:

    python3 tools/parity_server.py --data <ordner> --port <n> --now <unix> [--demo] [--release-api <url>] [--steam <ordner>]

Feste Uhrzeit: `time.time()` und `datetime.now()` (Dateiname des CSV-Exports) liefern `--now`. Update-Weg wie bei C#
unter Linux: „manual“; die GitHub-API-Adresse zeigt auf `--release-api`. Beendet sich über POST /api/quit.
"""

import argparse
import os
import sys
import threading
import time
from datetime import datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--data", required=True)
    p.add_argument("--port", type=int, required=True)
    p.add_argument("--now", type=float, required=True)
    p.add_argument("--demo", action="store_true")
    p.add_argument("--release-api")
    p.add_argument("--steam")
    args = p.parse_args()

    fixed = args.now
    time.time = lambda: fixed  # noqa: E731 – alle Module lesen die Uhr über time.time()

    from novatally import demo, library, server, updater
    from novatally.db import Database

    class FixedDatetime(datetime):
        @classmethod
        def now(cls, tz=None):
            return datetime.fromtimestamp(fixed, tz)

    server.datetime = FixedDatetime
    updater.mode = lambda: "manual"
    if args.release_api:
        updater.LATEST_API = args.release_api

    folder = Path(args.data)
    if args.demo:
        folder = folder / "demo"
    folder.mkdir(parents=True, exist_ok=True)
    db = Database(folder / "novatally.db")
    ctx = server.AppContext(db, None, folder, demo=args.demo)
    srv = server.start_server(ctx, args.port)
    if args.demo:
        demo.fill(db)
        demo.start_running(db)
        ctx.tracker_note = "Demo-Modus: Es wird nichts erfasst."
    else:
        db.auto_exclude(f"steam:{appid}" for appid in library.STEAM_EXCLUDED_APPIDS)
        db.apply_only_exe_defaults()
        db.close_stale_sessions()
        # ohne Tracker – derselbe Hinweis wie bei NovaTally.Cli serve (der Tracker kommt mit der Windows-App)
        ctx.tracker_note = "Die Spielerkennung folgt mit der Windows-App (NovaTally 2.0)."
    db.set_setting("first_run_done", True)
    ctx.steam_path = args.steam

    stop = threading.Event()
    ctx.request_quit = stop.set
    print("bereit", flush=True)
    stop.wait()
    srv.shutdown()
    srv.server_close()
    db.close()
    return 0


if __name__ == "__main__":
    os.environ.setdefault("TZ", "Europe/Berlin")
    time.tzset()
    sys.exit(main())
