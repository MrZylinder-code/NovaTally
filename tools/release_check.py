"""Prüft die Release-Workflows und den Übergang von NovaTally 1.7.0 auf 2.0.

1. Beide Workflows (.github/workflows/tests.yml, release.yml) laden mit PyYAML.
2. release.yml lädt genau diese Dateien hoch: NovaTally-Setup.exe, NovaTally-WebSetup.exe, NovaTally-portable.zip,
   je mit .sha256 – und kein NovaTally.exe mehr (die Einzel-EXE gibt es in 2.0 nicht).
3. Der Updater von **v1.7.0** (aus dem Git-Tag, unverändert) gegen ein solches Release:
   - installiert als Einzel-EXE (Modus „exe“): `installable: false` → die Oberfläche zeigt „Zum Download“ mit der
     Release-Seite statt „Jetzt aktualisieren“; kein Absturz, nichts wird ersetzt;
   - fällt die GitHub-API aus (Ausweichweg über die Release-Seite, meldet „installable“ ohne Asset-Liste), scheitert
     das Laden der fehlenden NovaTally.exe mit einer verständlichen Meldung – die laufende EXE bleibt;
   - im Modus „setup“ (z. B. unter C:\\Program Files) startet 1.7.0 den neuen NovaTally-Setup.exe.
   Dazu der Updater von 1.8.0 (Python, dieses Repo): Programmordner → Modus „setup“ → installierbar.
4. Der Release-Text zeigt den Hinweis für 1.x im Teil, den die Update-Suche anzeigt (vor „### Installation“).

Aufruf:  python tools/release_check.py   (braucht PyYAML und den Git-Tag v1.7.0: git fetch --depth=1 origin tag v1.7.0)
"""

import io
import json
import re
import subprocess
import sys
import tarfile
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OLD_TAG = "v1.7.0"
NEW_TAG = "v2.0.0"
EXPECTED = ["NovaTally-Setup.exe", "NovaTally-Setup.exe.sha256", "NovaTally-WebSetup.exe", "NovaTally-WebSetup.exe.sha256",
            "NovaTally-portable.zip", "NovaTally-portable.zip.sha256"]
NOTES = "### Neu\n- NovaTally 2.0\n\n**Von NovaTally 1.x:** einmal *NovaTally-Setup.exe* herunterladen …\n\n### Installation\n- …"

failures = []


def check(cond, msg):
    print(("OK: " if cond else "FEHLER: ") + msg)
    if not cond:
        failures.append(msg)


def release_assets():
    """Dateinamen aus dem Schritt `gh release create` in release.yml."""
    import yaml

    workflows = {}
    for name in ("tests.yml", "release.yml"):
        with open(ROOT / ".github" / "workflows" / name, encoding="utf-8") as f:
            workflows[name] = yaml.safe_load(f)
        check(isinstance(workflows[name].get("jobs"), dict) and workflows[name]["jobs"], f"{name} lädt mit PyYAML")
    runs = [s.get("run", "") for job in workflows["release.yml"]["jobs"].values() for s in job.get("steps", [])]
    create = [r for r in runs if "gh release create" in r]
    check(len(create) == 1, "release.yml hat genau einen Schritt 'gh release create'")
    text = create[0].replace("`\n", " ").split(" --")[0] if create else ""  # nur die Dateien, ohne --notes-file
    files = [Path(t.replace("\\", "/")).name for t in re.findall(r"dist[\\/][^\s`]+", text)]
    return files


def run_old_updater(old_dir, assets):
    """Läuft in einem eigenen Prozess mit dem Paket `novatally` von v1.7.0."""
    sys.path.insert(0, old_dir)
    import urllib.error

    from novatally import __version__, updater

    check(__version__ == OLD_TAG.lstrip("v"), f"Updater von {OLD_TAG} geladen (Version {__version__})")
    base = updater.DOWNLOAD_PREFIX + NEW_TAG + "/"
    page = f"https://github.com/{updater.REPO}/releases/tag/{NEW_TAG}"
    release = {"tag_name": NEW_TAG, "html_url": page, "body": NOTES,
               "assets": [{"name": a, "browser_download_url": base + a} for a in assets]}
    fetched = []

    def fetch(url, timeout=15):
        fetched.append(url)
        if url == updater.LATEST_API:
            return json.dumps(release).encode("utf-8")
        raise urllib.error.HTTPError(url, 404, "Not Found", {}, None)

    def resolve(url, timeout=15):
        return page

    updater.check_release.__defaults__ = (__version__, fetch, resolve)

    # Installiert als Einzel-EXE in %LOCALAPPDATA%\Programs (beschreibbar) -> Modus "exe"
    check(updater.select_mode(True, True, True, False) == "exe", "1.7.0 (installiert, beschreibbar) nutzt den Modus 'exe'")
    updater.mode = lambda: "exe"
    info = updater.check()
    public = {k: info.get(k) for k in ("mode", "current", "latest", "newer", "notes", "url", "installable")}
    check(public["newer"] is True and public["latest"] == NEW_TAG.lstrip("v"), f"1.7.0 findet {NEW_TAG} als neuere Version")
    check(public["installable"] is False, "1.7.0 meldet installable: false (kein NovaTally.exe im Release)")
    check(public["url"] == page, "… und bietet die Release-Seite zum Download an")
    check("Von NovaTally 1.x" in public["notes"] and "### Installation" not in public["notes"],
          "… mit dem Hinweis für 1.x in den angezeigten Änderungen")
    check(info.get("setup_url") == base + "NovaTally-Setup.exe", "der neue Installer steht im Release")
    try:
        updater.download_verified(info, tempfile.mkdtemp())
        check(False, "1.7.0 'exe': Laden ohne NovaTally.exe muss scheitern")
    except updater.UpdateError as e:
        check("fehlt" in str(e), f"1.7.0 'exe': Laden bricht verständlich ab ({e})")

    # GitHub-API nicht erreichbar -> Ausweichweg über die Release-Seite: meldet "installable", die EXE fehlt aber
    def fetch_no_api(url, timeout=15):
        if url == updater.LATEST_API:
            raise urllib.error.HTTPError(url, 403, "rate limit", {}, None)
        return fetch(url)

    updater.check_release.__defaults__ = (__version__, fetch_no_api, resolve)
    info = updater.check()
    check(info["installable"] is True and info["exe_url"] == base + "NovaTally.exe",
          "Ausweichweg ohne API: 1.7.0 hält die EXE für ladbar (wie bisher)")
    with tempfile.TemporaryDirectory() as d:
        try:
            updater.download_verified(info, d, fetch=fetch)
            check(False, "Laden der fehlenden NovaTally.exe muss scheitern")
        except updater.UpdateError as e:
            check("404" in str(e), f"… das Laden scheitert verständlich ({e})")
        check(not list(Path(d).iterdir()), "… und legt nichts ab (die laufende EXE bleibt unverändert)")

    # Modus "setup" (z. B. Installation unter C:\Program Files): 1.7.0 startet den neuen Installer
    updater.check_release.__defaults__ = (__version__, fetch, resolve)
    updater.mode = lambda: "setup"
    info = updater.check()
    check(info["installable"] is True, "1.7.0 im Modus 'setup' kann den neuen NovaTally-Setup.exe laden")


def run_current_updater(assets):
    """Python 1.8.0 aus diesem Repo (Programmordner, per Setup installiert) -> Modus 'setup'."""
    sys.path.insert(0, str(ROOT))
    from novatally import updater

    base = updater.DOWNLOAD_PREFIX + NEW_TAG + "/"
    release = {"tag_name": NEW_TAG, "html_url": "x", "body": NOTES,
               "assets": [{"name": a, "browser_download_url": base + a} for a in assets]}
    mode = updater.select_mode(True, True, True, False, onedir=True, installed=True)
    check(mode == "setup", "1.8.0 (Python-Programmordner) nutzt den Modus 'setup'")
    info = updater.check_release("1.8.0", fetch=lambda url, timeout=15: json.dumps(release).encode("utf-8"))
    check(bool(info.get("setup_url") and info.get("setup_sha_url")), "1.8.0 findet NovaTally-Setup.exe samt Prüfsumme")


def main():
    if len(sys.argv) == 3 and sys.argv[1] == "--old":
        run_old_updater(sys.argv[2], json.loads(sys.stdin.read()))
        return 1 if failures else 0

    assets = release_assets()
    check(sorted(assets) == sorted(EXPECTED), f"release.yml lädt hoch: {', '.join(assets)}")
    check("NovaTally.exe" not in assets, "kein Asset NovaTally.exe mehr")

    script = (ROOT / "tools" / "release_assets.ps1").read_text(encoding="utf-8-sig")
    script = script[script.index('@"'):]  # der Release-Text (Here-String)
    hint, install = script.find("Von NovaTally 1.x"), script.find("### Installation")
    check(0 <= hint < install, "Release-Text: Hinweis für 1.x steht vor '### Installation' (die Update-Suche zeigt ihn)")

    run_current_updater(assets)

    archive = subprocess.run(["git", "archive", OLD_TAG, "novatally"], cwd=ROOT, capture_output=True)
    if archive.returncode != 0:
        check(False, f"Git-Tag {OLD_TAG} fehlt ({archive.stderr.decode().strip()}) – git fetch --depth=1 origin tag {OLD_TAG}")
    else:
        with tempfile.TemporaryDirectory() as old:
            with tarfile.open(fileobj=io.BytesIO(archive.stdout)) as tar:
                tar.extractall(old, filter="data")
            r = subprocess.run([sys.executable, "-I", __file__, "--old", old], input=json.dumps(assets),
                               capture_output=True, text=True)
            print(r.stdout, end="")
            print(r.stderr, end="", file=sys.stderr)
            check(r.returncode == 0, f"Übergang von {OLD_TAG}")
    print(f"{len(failures)} Fehler" if failures else "Release-Prüfung bestanden.")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
