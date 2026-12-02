"""SQLite-Datenbank: Schema und alle Lese-/Schreibfunktionen.

Eine einzige Verbindung (check_same_thread=False), abgesichert durch ein Lock,
damit Tracker-Thread und Server-Threads sie gemeinsam nutzen können.
"""

import json
import os
import sqlite3
import threading
import time

from .config import MIN_SESSION_SECONDS

SCHEMA = """
CREATE TABLE IF NOT EXISTS games (
    id      INTEGER PRIMARY KEY,
    key     TEXT UNIQUE NOT NULL,
    name    TEXT NOT NULL,
    source  TEXT NOT NULL DEFAULT '',
    appid   TEXT,
    path    TEXT,
    ignored INTEGER NOT NULL DEFAULT 0,
    created INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS sessions (
    id      INTEGER PRIMARY KEY,
    game_id INTEGER NOT NULL REFERENCES games(id) ON DELETE CASCADE,
    start   INTEGER NOT NULL,
    end     INTEGER NOT NULL,
    open    INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS idx_sessions_start ON sessions(start);
CREATE INDEX IF NOT EXISTS idx_sessions_game ON sessions(game_id);
CREATE TABLE IF NOT EXISTS settings (
    key   TEXT PRIMARY KEY,
    value TEXT
);
CREATE TABLE IF NOT EXISTS game_exes (
    game_id   INTEGER NOT NULL REFERENCES games(id) ON DELETE CASCADE,
    exe       TEXT NOT NULL,          -- Dateiname in Kleinbuchstaben, z. B. 'league of legends.exe'
    display   TEXT,                   -- wie Windows ihn meldet, z. B. 'League of Legends.exe'
    last_seen INTEGER,
    PRIMARY KEY (game_id, exe)
);
CREATE TABLE IF NOT EXISTS prior_time (
    key      TEXT PRIMARY KEY,        -- Spiel-Schlüssel, z. B. 'steam:730' (auch für noch unbekannte Spiele)
    seconds  INTEGER NOT NULL,        -- vor NovaTally gespielt, ohne die von NovaTally gezählte Zeit
    source   TEXT NOT NULL,           -- woher: 'steam'
    imported INTEGER NOT NULL         -- wann übernommen
);
"""

# Spiele, bei denen von Haus aus nur ein bestimmtes Programm zählt (Name in Kleinbuchstaben -> EXE).
# League of Legends: Der Client (LeagueClient*.exe) liegt im Spielordner – gezählt wird nur das Match.
DEFAULT_ONLY_EXE = {
    "league of legends": "league of legends.exe",
}


def norm_path(path: str) -> str:
    """Pfad vergleichbar machen (unter Windows: Kleinschreibung, Backslashes)."""
    return os.path.normcase(os.path.normpath(path))


class Database:
    def __init__(self, path):
        self.path = str(path)
        self.lock = threading.RLock()
        self.conn = sqlite3.connect(self.path, check_same_thread=False, isolation_level=None, timeout=10)
        self.conn.row_factory = sqlite3.Row
        with self.lock:
            self.conn.execute("PRAGMA journal_mode=WAL")
            self.conn.execute("PRAGMA synchronous=NORMAL")
            self.conn.execute("PRAGMA foreign_keys=ON")
            self.conn.executescript(SCHEMA)
            self._migrate()

    def _migrate(self):
        """Ältere Datenbanken um neue Spalten ergänzen."""
        cols = {r["name"] for r in self.conn.execute("PRAGMA table_info(games)").fetchall()}
        if "only_exe" not in cols:
            # Nur dieses Programm (Dateiname, klein) zählt als Spielzeit – NULL: alle Programme im Spielordner
            self.conn.execute("ALTER TABLE games ADD COLUMN only_exe TEXT")
        for col in ("icon_v", "cover_v"):  # Logo-Versionen (siehe art.py), NULL: kein Bild
            if col not in cols:
                self.conn.execute(f"ALTER TABLE games ADD COLUMN {col} INTEGER")
        if "merged_into" not in cols:
            # Zusammengeführt: Die Sitzungen gehören jetzt diesem Spiel; der Eintrag bleibt nur, damit der
            # Tracker das Programm wiedererkennt und dem Ziel zuordnet.
            self.conn.execute("ALTER TABLE games ADD COLUMN merged_into INTEGER")

    # ------------------------------------------------------------------ intern
    def _all(self, sql, args=()):
        with self.lock:
            return [dict(r) for r in self.conn.execute(sql, args).fetchall()]

    def _one(self, sql, args=()):
        with self.lock:
            row = self.conn.execute(sql, args).fetchone()
            return dict(row) if row else None

    def _run(self, sql, args=()):
        with self.lock:
            return self.conn.execute(sql, args)

    def close(self):
        with self.lock:
            self.conn.close()

    # --------------------------------------------------------------- settings
    def get_setting(self, key, default=None):
        row = self._one("SELECT value FROM settings WHERE key=?", (key,))
        if row is None or row["value"] is None:
            return default
        try:
            return json.loads(row["value"])
        except ValueError:
            return default

    def set_setting(self, key, value):
        self._run(
            "INSERT INTO settings(key, value) VALUES(?, ?) "
            "ON CONFLICT(key) DO UPDATE SET value=excluded.value",
            (key, json.dumps(value)),
        )

    # ------------------------------------------------------------------ games
    def get_or_create_game(self, key, name, source, appid=None, path=None):
        with self.lock:
            row = self._one("SELECT * FROM games WHERE key=?", (key,))
            if row:
                if appid and not row["appid"]:
                    self._run("UPDATE games SET appid=? WHERE id=?", (appid, row["id"]))
                    row["appid"] = appid
                return row
            cur = self._run(
                "INSERT INTO games(key, name, source, appid, path, created, only_exe) VALUES(?,?,?,?,?,?,?)",
                (key, name, source, appid, path, int(time.time()), DEFAULT_ONLY_EXE.get((name or "").lower())),
            )
            return self.game(cur.lastrowid)

    # ------------------------------------------------- welches Programm zählt
    def only_exe_map(self):
        """{key: exe} für Spiele, bei denen nur ein bestimmtes Programm zählt."""
        return {r["key"]: r["only_exe"] for r in self._all("SELECT key, only_exe FROM games WHERE only_exe IS NOT NULL")}

    def set_only_exe(self, game_id, exe):
        self._run("UPDATE games SET only_exe=? WHERE id=?", ((exe or "").lower() or None, game_id))

    def apply_only_exe_defaults(self):
        """Vorgaben (z. B. League of Legends) einmalig auf bestehende Spiele anwenden – eigene Wahl bleibt."""
        done = set(self.get_setting("only_exe_defaults", []) or [])
        changed = []
        for g in self._all("SELECT id, name, only_exe FROM games"):
            exe = DEFAULT_ONLY_EXE.get((g["name"] or "").lower())
            if exe and g["id"] not in done:
                if g["only_exe"] is None:
                    self.set_only_exe(g["id"], exe)
                    changed.append(g["name"])
                done.add(g["id"])
        self.set_setting("only_exe_defaults", sorted(done))
        return changed

    def record_exe(self, key, exe, display, now):
        """Merkt sich, welches Programm bei einem Spiel lief. False, wenn es das Spiel noch nicht gibt."""
        with self.lock:
            row = self._one("SELECT id FROM games WHERE key=?", (key,))
            if not row:
                return False
            self._run(
                "INSERT INTO game_exes(game_id, exe, display, last_seen) VALUES(?,?,?,?) "
                "ON CONFLICT(game_id, exe) DO UPDATE SET display=excluded.display, last_seen=excluded.last_seen",
                (row["id"], exe.lower(), display, int(now)),
            )
            return True

    def game_exes(self, game_id):
        return self._all("SELECT exe, display, last_seen FROM game_exes WHERE game_id=? ORDER BY last_seen DESC",
                         (game_id,))

    def game(self, game_id):
        return self._one("SELECT * FROM games WHERE id=?", (game_id,))

    def game_by_key(self, key):
        return self._one("SELECT * FROM games WHERE key=?", (key,))

    def games(self, include_ignored=False):
        sql = "SELECT * FROM games WHERE merged_into IS NULL"
        if not include_ignored:
            sql += " AND ignored=0"
        return self._all(sql + " ORDER BY name COLLATE NOCASE")

    def ignored_games(self):
        return self._all("SELECT * FROM games WHERE ignored=1 AND merged_into IS NULL ORDER BY name COLLATE NOCASE")

    def ignored_keys(self):
        return {r["key"] for r in self._all("SELECT key FROM games WHERE ignored=1")}

    def rename_game(self, game_id, name):
        self._run("UPDATE games SET name=? WHERE id=?", (name, game_id))

    def set_ignored(self, game_id, ignored):
        self._run("UPDATE games SET ignored=? WHERE id=?", (1 if ignored else 0, game_id))

    def auto_exclude(self, keys):
        """Bekannte Nicht-Spiele einmalig ausschließen (der Nutzer kann sie danach wieder einschließen)."""
        done = set(self.get_setting("auto_excluded", []) or [])
        changed = []
        for key in keys:
            if key in done:
                continue
            row = self.game_by_key(key)
            if row:
                if not row["ignored"]:
                    self.set_ignored(row["id"], True)
                    changed.append(row["name"])
                done.add(key)
        self.set_setting("auto_excluded", sorted(done))
        return changed

    def add_manual_game(self, exe, name):
        key = "exe:" + norm_path(exe)
        with self.lock:
            row = self.game_by_key(key)
            if row:
                self._run("UPDATE games SET name=?, ignored=0 WHERE id=?", (name, row["id"]))
                return self.game(row["id"])
            return self.get_or_create_game(key, name, "manual", None, exe)

    def manual_games(self):
        return self._all("SELECT * FROM games WHERE source='manual'")

    # ------------------------------------------------------- zusammenführen
    def alias_map(self):
        """{key eines zusammengeführten Spiels: key des Ziels} – für den Tracker."""
        return {r["key"]: r["target"] for r in self._all(
            "SELECT g.key, t.key AS target FROM games g JOIN games t ON t.id = g.merged_into "
            "WHERE g.merged_into IS NOT NULL")}

    def resolve(self, game_id):
        """Zusammengeführte Spiele auf ihr Ziel abbilden (None, wenn es das Spiel nicht gibt)."""
        g = self.game(game_id)
        if g and g.get("merged_into"):
            g = self.game(g["merged_into"])
        return g

    def merge_games(self, source_id, target_id):
        """Alle Sitzungen und gesehenen Programme von source zu target verschieben.

        Der Eintrag von source bleibt als Verweis erhalten (merged_into), damit das Programm künftig für target
        zählt. Gibt die Zahl der verschobenen Sitzungen zurück.
        """
        if source_id == target_id:
            raise ValueError("Ein Spiel kann nicht mit sich selbst zusammengeführt werden.")
        with self.lock:
            src, dst = self.game(source_id), self.game(target_id)
            if not src or not dst or src.get("merged_into") or dst.get("merged_into"):
                raise LookupError("Spiel nicht gefunden")
            self.conn.execute("BEGIN")
            try:
                moved = self.conn.execute("UPDATE sessions SET game_id=? WHERE game_id=?",
                                          (target_id, source_id)).rowcount
                self.conn.execute(
                    "INSERT INTO game_exes(game_id, exe, display, last_seen) "
                    "SELECT ?, exe, display, last_seen FROM game_exes WHERE game_id=? "
                    "ON CONFLICT(game_id, exe) DO UPDATE SET last_seen=MAX(COALESCE(last_seen, 0), "
                    "COALESCE(excluded.last_seen, 0))",
                    (target_id, source_id))
                self.conn.execute("DELETE FROM game_exes WHERE game_id=?", (source_id,))
                self._union_overlaps(target_id)
                # Was schon auf source zeigte, zeigt jetzt direkt auf target (keine Ketten)
                self.conn.execute("UPDATE games SET merged_into=? WHERE merged_into=?", (target_id, source_id))
                self.conn.execute("UPDATE games SET merged_into=? WHERE id=?", (target_id, source_id))
                self.conn.execute("COMMIT")
            except Exception:
                self.conn.execute("ROLLBACK")
                raise
            return moved

    def union_overlaps(self, game_id):
        """Überschneidende Sitzungen eines Spiels vereinigen (z. B. nachdem der Tracker eine laufende Sitzung
        nach dem Zusammenführen weitergeführt hat)."""
        with self.lock:
            self.conn.execute("BEGIN")
            try:
                self._union_overlaps(game_id)
                self.conn.execute("COMMIT")
            except Exception:
                self.conn.execute("ROLLBACK")
                raise

    def _union_overlaps(self, game_id):
        """Sich überschneidende Sitzungen eines Spiels zu einer zusammenfassen – sonst zählte z. B. die Zeit
        doppelt, in der Launcher-Ordner und Spielordner (zwei Einträge) gleichzeitig liefen.

        Trifft eine abgeschlossene auf eine laufende Sitzung, bleibt die laufende erhalten (der Tracker kennt ihre
        ID). Zwei laufende Sitzungen bleiben getrennt; die überzählige beendet Tracker.rekey() und vereinigt dann.
        """
        rows = self.conn.execute("SELECT id, start, end, open FROM sessions WHERE game_id=? ORDER BY start, id",
                                 (game_id,)).fetchall()
        cur = None
        for r in map(dict, rows):
            if cur is not None and r["start"] < cur["end"] and not (cur["open"] and r["open"]):
                keep, drop = (r, cur) if r["open"] else (cur, r)
                keep["start"], keep["end"] = cur["start"], max(cur["end"], r["end"])
                self.conn.execute("UPDATE sessions SET start=?, end=? WHERE id=?",
                                  (keep["start"], keep["end"], keep["id"]))
                self.conn.execute("DELETE FROM sessions WHERE id=?", (drop["id"],))
                cur = keep
            elif cur is None or r["end"] >= cur["end"]:
                cur = r

    # --------------------------------------------------------------- sessions
    def start_session(self, game_id, now):
        cur = self._run(
            "INSERT INTO sessions(game_id, start, end, open) VALUES(?,?,?,1)",
            (game_id, int(now), int(now)),
        )
        return cur.lastrowid

    def touch_sessions(self, session_ids, now):
        """Heartbeat: Ende der offenen Sitzungen auf jetzt setzen."""
        if not session_ids:
            return
        with self.lock:
            self.conn.executemany(
                "UPDATE sessions SET end=? WHERE id=? AND open=1",
                [(int(now), sid) for sid in session_ids],
            )

    def end_session(self, session_id, end):
        """Sitzung schließen; zu kurze Sitzungen werden gelöscht. Gibt True zurück, wenn sie bleibt."""
        with self.lock:
            row = self._one("SELECT start FROM sessions WHERE id=?", (session_id,))
            if not row:
                return False
            end = max(int(end), row["start"])
            if end - row["start"] < MIN_SESSION_SECONDS:
                self._run("DELETE FROM sessions WHERE id=?", (session_id,))
                return False
            self._run("UPDATE sessions SET end=?, open=0 WHERE id=?", (end, session_id))
            return True

    def close_stale_sessions(self):
        """Beim Programmstart: offene Sitzungen beim letzten Heartbeat beenden."""
        with self.lock:
            self._run("DELETE FROM sessions WHERE open=1 AND end - start < ?", (MIN_SESSION_SECONDS,))
            cur = self._run("UPDATE sessions SET open=0 WHERE open=1")
            return cur.rowcount

    def delete_open_sessions(self):
        self._run("DELETE FROM sessions WHERE open=1")

    def session(self, session_id):
        return self._one("SELECT * FROM sessions WHERE id=?", (session_id,))

    def overlapping_session(self, game_id, start, end, exclude_id=None):
        """Eine andere Sitzung desselben Spiels, die sich mit [start, end) überschneidet – sonst None."""
        return self._one(
            "SELECT * FROM sessions WHERE game_id=? AND start < ? AND end > ? AND id IS NOT ? LIMIT 1",
            (game_id, int(end), int(start), exclude_id))

    def add_session(self, game_id, start, end):
        cur = self._run("INSERT INTO sessions(game_id, start, end, open) VALUES(?,?,?,0)",
                        (game_id, int(start), int(end)))
        return cur.lastrowid

    def update_session(self, session_id, start, end):
        cur = self._run("UPDATE sessions SET start=?, end=? WHERE id=? AND open=0",
                        (int(start), int(end), session_id))
        return cur.rowcount > 0

    def delete_session(self, session_id):
        cur = self._run("DELETE FROM sessions WHERE id=? AND open=0", (session_id,))
        return cur.rowcount > 0

    def insert_sessions(self, rows):
        """Viele Sitzungen auf einmal (Demo-Daten): [(game_id, start, end), ...]."""
        with self.lock:
            self.conn.execute("BEGIN")
            try:
                self.conn.executemany(
                    "INSERT INTO sessions(game_id, start, end, open) VALUES(?,?,?,0)", rows
                )
                self.conn.execute("COMMIT")
            except Exception:
                self.conn.execute("ROLLBACK")
                raise

    def set_art_version(self, game_id, column, value):
        if column not in ("icon_v", "cover_v"):
            raise ValueError(column)
        self._run(f"UPDATE games SET {column}=? WHERE id=?", (value, game_id))

    def top_game_ids(self, limit):
        """IDs der Spiele mit der meisten Spielzeit (nicht ausgeschlossen) – absteigend, bei Gleichstand nach ID."""
        return [r["game_id"] for r in self._all(
            "SELECT s.game_id, SUM(s.end - s.start) AS t FROM sessions s JOIN games g ON g.id = s.game_id "
            "WHERE g.ignored=0 GROUP BY s.game_id ORDER BY t DESC, s.game_id LIMIT ?", (int(limit),))]

    # ------------------------------------------- vorher gespielt (z. B. Steam)
    def game_seconds(self, game_id):
        """Von NovaTally gezählte Zeit eines Spiels (alle Sitzungen, laufende bis zum letzten Heartbeat)."""
        return self._one("SELECT COALESCE(SUM(end - start), 0) AS t FROM sessions WHERE game_id=?", (game_id,))["t"]

    def import_prior_times(self, source, seconds_by_key, now=None):
        """Spielzeit von vorher übernehmen (wiederholbar: ersetzt alle Werte dieser Quelle).

        Gespeichert wird max(0, Zeit laut Quelle − von NovaTally gezählte Zeit), damit nichts doppelt zählt:
        Die Quelle (Steam) zählt auch alles mit, was NovaTally seit der Installation erfasst hat.
        Gibt {"apps", "stored", "known"} zurück.
        """
        now = int(time.time() if now is None else now)
        rows, known = [], 0
        with self.lock:
            # Zusammengeführte Einträge teilen sich ein Ziel: dessen gezählte Zeit nur einmal abziehen
            groups = {}  # Ziel-ID (bzw. Schlüssel bei unbekannten Spielen) -> [(key, Sekunden, bekannt)]
            for key, seconds in seconds_by_key.items():
                game = self.game_by_key(key)
                target = self.resolve(game["id"]) if game else None
                groups.setdefault(target["id"] if target else key, []).append((key, int(seconds), bool(game)))
            for gid, items in groups.items():
                rest = int(self.game_seconds(gid)) if isinstance(gid, int) else 0
                for key, seconds, is_known in sorted(items, key=lambda x: (-x[1], x[0])):
                    sub = min(rest, seconds)
                    rest -= sub
                    if seconds - sub > 0:
                        rows.append((key, seconds - sub, source, now))
                        known += 1 if is_known else 0
            self.conn.execute("BEGIN")
            try:
                self.conn.execute("DELETE FROM prior_time WHERE source=?", (source,))
                self.conn.executemany("INSERT OR REPLACE INTO prior_time(key, seconds, source, imported) "
                                      "VALUES(?,?,?,?)", rows)
                self.conn.execute("COMMIT")
            except Exception:
                self.conn.execute("ROLLBACK")
                raise
        return {"apps": len(seconds_by_key), "stored": len(rows), "known": known}

    def clear_prior_times(self, source):
        return self._run("DELETE FROM prior_time WHERE source=?", (source,)).rowcount

    def prior_info(self, source):
        row = self._one("SELECT COUNT(*) AS n, MAX(imported) AS last FROM prior_time WHERE source=?", (source,))
        return {"count": row["n"], "last": row["last"]}

    def prior_by_game(self):
        """{game_id: Sekunden vorher} – zusammengeführte Spiele zählen beim Ziel."""
        out = {}
        for r in self._all("SELECT g.id, g.merged_into, p.seconds FROM prior_time p JOIN games g ON g.key = p.key"):
            gid = r["merged_into"] or r["id"]
            out[gid] = out.get(gid, 0) + r["seconds"]
        return out

    def prior_detail(self, game_id):
        """Vorher gespielt für ein Spiel samt zusammengeführter Einträge: {"seconds", "imported"} bzw. None."""
        row = self._one(
            "SELECT COALESCE(SUM(p.seconds), 0) AS seconds, MAX(p.imported) AS imported FROM prior_time p "
            "JOIN games g ON g.key = p.key WHERE g.id=? OR g.merged_into=?", (game_id, game_id))
        return row if row and row["seconds"] else None

    def backup_to(self, path):
        """Konsistente Kopie der Datenbank (auch während NovaTally schreibt) – atomar nach path."""
        path = str(path)
        tmp = path + ".tmp"
        with self.lock:
            dest = sqlite3.connect(tmp)
            try:
                self.conn.backup(dest)
            finally:
                dest.close()
        os.replace(tmp, path)

    def games_without_icon(self):
        """Gespielte Spiele ohne Programmsymbol, deren EXE sich finden lassen könnte."""
        return self._all(
            "SELECT * FROM games g WHERE g.icon_v IS NULL AND g.ignored=0 AND g.merged_into IS NULL "
            "AND (g.key LIKE 'exe:%' OR g.path IS NOT NULL) "
            "AND EXISTS (SELECT 1 FROM sessions s WHERE s.game_id=g.id) ORDER BY g.id"
        )

    def session_count(self):
        return self._one("SELECT COUNT(*) AS n FROM sessions")["n"]

    def all_sessions(self, include_ignored=False):
        """Alle Sitzungen mit Spielinfos, älteste zuerst."""
        sql = (
            "SELECT s.id, s.game_id, s.start, s.end, s.open, g.name, g.appid, g.source, g.icon_v, g.cover_v, g.ignored "
            "FROM sessions s JOIN games g ON g.id = s.game_id"
        )
        if not include_ignored:
            sql += " WHERE g.ignored=0"
        return self._all(sql + " ORDER BY s.start")

    def recent_sessions(self, limit=300):
        return self._all(
            "SELECT s.id, s.game_id, s.start, s.end, s.open, g.name, g.appid, g.source, g.icon_v, g.cover_v "
            "FROM sessions s JOIN games g ON g.id = s.game_id WHERE g.ignored=0 "
            "ORDER BY s.start DESC LIMIT ?",
            (int(limit),),
        )

    def game_sessions(self, game_id):
        return self._all(
            "SELECT id, game_id, start, end, open FROM sessions WHERE game_id=? ORDER BY start DESC",
            (game_id,),
        )

    def open_sessions(self):
        return self._all(
            "SELECT s.id, s.game_id, s.start, s.end, g.name, g.appid, g.source, g.icon_v, g.cover_v "
            "FROM sessions s JOIN games g ON g.id = s.game_id "
            "WHERE s.open=1 AND g.ignored=0 ORDER BY s.start"
        )

    def last_closed_session(self):
        return self._one(
            "SELECT s.id, s.game_id, s.start, s.end, g.name, g.appid, g.source, g.icon_v, g.cover_v "
            "FROM sessions s JOIN games g ON g.id = s.game_id "
            "WHERE s.open=0 AND g.ignored=0 ORDER BY s.end DESC LIMIT 1"
        )
