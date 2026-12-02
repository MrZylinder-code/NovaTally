"""Parität NovaTally 2.0 (C#) ↔ 1.x (Python): dieselbe Datenbank, dieselbe feste Uhrzeit, dasselbe JSON?

Vergleicht für jede Szene die Auswertungen von novatally.stats/backup/db mit denen von dotnet/NovaTally.Cli:
overview (alle Zeiträume), games_list, game_detail (jedes Spiel), sessions_list, status_running, weekly_review,
weekly_due, Farbplätze, Sicherungen, vorher gespielt, Einstellungen.

Szenen (je feste Uhrzeit):
  python-demo   Demo-DB von Python (seed=42) + laufende Sitzung
  cs-edit       dieselbe DB, danach von C# bearbeitet (zusammenführen, nachtragen, ausblenden …) – Python liest sie
  cs-demo       Demo-DB von C# – Python liest sie
  schema-vX     Test-DB im Schema einer alten Version, von C# ergänzt – Python liest sie

Zeitzone fest Europe/Berlin (Sommerzeitwechsel in den Daten). Aufruf (baut das CLI, falls nötig):

    python3 tools/parity.py [--keep]
"""

import argparse
import json
import os
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import time
from datetime import datetime
from pathlib import Path

os.environ["TZ"] = "Europe/Berlin"
time.tzset()

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from novatally import backup, demo, stats  # noqa: E402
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
