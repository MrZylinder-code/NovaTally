"""Erzeugt Test-Datenbanken im Schema älterer NovaTally-Versionen (für MigrationTests.cs).

Lädt db.py der jeweiligen Version per `git show <tag>:novatally/db.py` und legt damit eine kleine Datenbank an –
so, wie sie ein Nutzer dieser Version auf der Platte hätte. Die Dateien sind eingecheckt; neu erzeugen nur, wenn
sich der Inhalt ändern soll:

    python3 dotnet/NovaTally.Tests/Fixtures/make_fixtures.py
"""

import importlib.util
import subprocess
import sys
import tempfile
import types
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
OUT = Path(__file__).resolve().parent
VERSIONS = ["v1.0.0", "v1.4.0", "v1.6.0", "v1.7.0"]
FIXED_NOW = 1_764_000_000  # 24.11.2025 – „created“ und Programm-Zeitstempel fest, damit die Dateien gleich bleiben


def load_db_module(tag, tmp):
    """db.py der Version als Modul eines kleinen Ersatzpakets laden (config/__init__ nur so weit nötig)."""
    pkg = Path(tmp) / f"nt_{tag.replace('.', '_')}"
    pkg.mkdir()
    (pkg / "__init__.py").write_text('APP_NAME = "NovaTally"\n')
    (pkg / "config.py").write_text("MIN_SESSION_SECONDS = 60\n")
    src = subprocess.run(["git", "show", f"{tag}:novatally/db.py"], cwd=ROOT, check=True, capture_output=True,
                         text=True).stdout
    (pkg / "db.py").write_text(src)
    sys.path.insert(0, tmp)
    mod = importlib.import_module(f"{pkg.name}.db")
    mod.time = types.SimpleNamespace(time=lambda: float(FIXED_NOW))
    return mod


def fill(db):
    has = lambda name: hasattr(db, name)  # noqa: E731
    cs = db.get_or_create_game("steam:730", "Counter-Strike 2", "steam", "730", "/spiele/steamapps/common/cs2")
    lol = db.get_or_create_game("folder:lol", "League of Legends", "riot", None, "/spiele/Riot Games/League of Legends")
    poe_old = db.get_or_create_game("folder:poe-launcher", "Path of Exile (Launcher)", "ggg")
    poe = db.get_or_create_game("folder:poe", "Path of Exile", "ggg", None, "/spiele/Path of Exile")
    we = db.get_or_create_game("steam:431960", "Wallpaper Engine", "steam", "431960")
    db.set_ignored(we["id"], True)
    man = db.add_manual_game("/spiele/eigene/Spiel.exe", "Eigenes Spiel")
    day = 1_763_420_400  # Di 18.11.2025 00:00 (Berlin)
    db.insert_sessions([
        (cs["id"], day + 19 * 3600, day + 21 * 3600),
        (cs["id"], day + 86400 + 23 * 3600, day + 2 * 86400 + 90 * 60),       # über Mitternacht
        (lol["id"], day + 2 * 86400 + 18 * 3600, day + 2 * 86400 + 18 * 3600 + 35 * 60),
        (poe_old["id"], day + 3 * 86400 + 20 * 3600, day + 3 * 86400 + 21 * 3600),
        (poe["id"], day + 3 * 86400 + 20 * 3600 + 1800, day + 3 * 86400 + 22 * 3600),  # überschneidet den Launcher
        (we["id"], day, day + 5 * 3600),
        (man["id"], day + 4 * 86400 + 10 * 3600, day + 4 * 86400 + 11 * 3600),
    ])
    sid = db.start_session(poe["id"], day + 5 * 86400 + 20 * 3600)          # „Absturz“: offene Sitzung bleibt
    db.touch_sessions([sid], day + 5 * 86400 + 20 * 3600 + 600)
    db.set_setting("theme", "light")
    if has("auto_exclude"):
        db.auto_exclude(["steam:431960"])
    if has("record_exe"):
        for exe in ("LeagueClient.exe", "League of Legends.exe"):
            db.record_exe("folder:lol", exe.lower(), exe, FIXED_NOW)
        db.record_exe("folder:poe-launcher", "pathofexile.exe", "PathOfExile.exe", FIXED_NOW)
    if has("set_art_version"):
        db.set_art_version(cs["id"], "icon_v", 2)
        db.set_art_version(cs["id"], "cover_v", 1)
    if has("merge_games"):
        db.merge_games(poe_old["id"], poe["id"])


def main():
    with tempfile.TemporaryDirectory() as tmp:
        for tag in VERSIONS:
            mod = load_db_module(tag, tmp)
            out = OUT / f"schema-{tag}.db"
            for suffix in ("", "-wal", "-shm"):
                Path(str(out) + suffix).unlink(missing_ok=True)
            db = mod.Database(out)
            fill(db)
            db.conn.execute("PRAGMA wal_checkpoint(TRUNCATE)")
            db.conn.execute("PRAGMA journal_mode=DELETE")  # eine einzelne Datei zum Einchecken
            db.close()
            print(out.name, out.stat().st_size, "Bytes")


if __name__ == "__main__":
    main()
