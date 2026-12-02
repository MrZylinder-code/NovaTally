"""Baut NovaTally mit PyInstaller – in zwei Varianten:

- dist/NovaTally/ (Programmordner, PyInstaller „onedir“): NovaTally.exe plus Ordner _internal. Diese Variante
  installieren NovaTally-Setup.exe und der Web-Installer. Sie entpackt sich beim Start nicht in einen Temp-Ordner,
  was der Microsoft Defender seltener für verdächtig hält.
- dist/NovaTally.exe (eine einzelne Datei, „onefile“): die portable Version zum Herunterladen. Ältere NovaTally-
  Versionen (bis 1.8.0) laden beim Update genau diese Datei.

Einzige Stelle mit den PyInstaller-Optionen – genutzt von build.bat und den GitHub-Workflows.
Aufruf (im Projektordner, mit installiertem PyInstaller):  python tools/build_exe.py [--variant both|onedir|onefile]
"""

import argparse
import os
import re
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def version_info(version):
    """Inhalt der Versionsdatei für PyInstaller (--version-file): Produktname, Version, Beschreibung in der EXE.

    EXE-Dateien ohne diese Angaben stuft der Microsoft Defender eher als verdächtig ein.
    """
    nums = [int(x) for x in re.findall(r"\d+", version)[:4]]
    nums += [0] * (4 - len(nums))
    vt = tuple(nums)
    strings = [
        ("CompanyName", "MrZylinder-code"),
        ("FileDescription", "NovaTally - Spielzeit-Tracker"),
        ("FileVersion", version),
        ("InternalName", "NovaTally"),
        ("LegalCopyright", "Copyright (c) 2026 MrZylinder-code, MIT-Lizenz"),
        ("OriginalFilename", "NovaTally.exe"),
        ("ProductName", "NovaTally"),
        ("ProductVersion", version),
    ]
    table = ",\n          ".join(f"StringStruct({k!r}, {v!r})" for k, v in strings)
    return f"""VSVersionInfo(
  ffi=FixedFileInfo(filevers={vt}, prodvers={vt}, mask=0x3f, flags=0x0, OS=0x40004,
                    fileType=0x1, subtype=0x0, date=(0, 0)),
  kids=[
    StringFileInfo([StringTable('040704B0', [
          {table}])]),
    VarFileInfo([VarStruct('Translation', [0x0407, 1200])])
  ]
)
"""


VARIANTS = ("onedir", "onefile")
CONTENTS_DIR = "_internal"  # Unterordner der onedir-Variante; NovaTally erkennt daran die Ordner-Installation


def pyinstaller_args(variant, extra, web, sep, workpath, distpath):
    """Aufrufparameter für PyInstaller – für beide Varianten gleich bis auf --onefile/--onedir."""
    if variant not in VARIANTS:
        raise ValueError(f"unbekannte Variante: {variant}")
    layout = ["--onefile"] if variant == "onefile" else ["--onedir", "--contents-directory", CONTENTS_DIR]
    return [
        *extra,
        "--noconfirm", "--clean", "--log-level", "WARN",
        "--workpath", workpath, "--distpath", distpath, "--specpath", workpath,
        "--noconsole", *layout, "--name", "NovaTally",
        "--icon", os.path.abspath(os.path.join(web, "icon.ico")),
        "--add-data", f"{os.path.abspath(web)}{sep}{web}",
        "--hidden-import", "pystray._win32",
        # Stammzertifikate für die Update-Suche (falls Windows sie noch nicht kennt)
        "--collect-data", "certifi",
        os.path.abspath("NovaTally.pyw"),
    ]


def dist_path(variant, windows):
    """Wohin PyInstaller die Variante legt. Ohne Windows heißt die Einzeldatei „NovaTally“ wie der Programmordner –
    sie kommt dann nach dist/portable."""
    if variant == "onefile" and not windows:
        return os.path.join("dist", "portable")
    return "dist"


def main(argv=None):
    parser = argparse.ArgumentParser(description="Baut NovaTally mit PyInstaller.")
    parser.add_argument("--variant", choices=("both", *VARIANTS), default="both",
                        help="onedir = Programmordner für den Installer, onefile = portable EXE (Standard: beide)")
    args = parser.parse_args(argv)
    try:
        import PyInstaller.__main__
    except ImportError:
        sys.exit("PyInstaller fehlt: python -m pip install pyinstaller")
    os.chdir(ROOT)
    sep = ";" if sys.platform == "win32" else ":"
    web = os.path.join("novatally", "web")
    if not os.path.exists(os.path.join(web, "icon.ico")):
        import make_icon  # liegt im selben Ordner

        make_icon.make_ico(os.path.join(web, "icon.ico"))
    # Eigenes Fenster: pywebview samt WebView2-DLLs und pythonnet (.NET-Brücke) mitnehmen
    extra = []
    for module, flag in (("webview", "--collect-all"), ("clr_loader", "--collect-all"), ("pythonnet", "--collect-all")):
        try:
            __import__(module)
            extra += [flag, module]
        except Exception:  # noqa: BLE001 – nicht installiert: Fenster fällt auf Edge zurück
            print(f"Hinweis: {module} nicht installiert – wird nicht eingepackt")
    if sys.platform == "win32":
        sys.path.insert(0, str(ROOT))
        from novatally import __version__

        vfile = os.path.join(tempfile.mkdtemp(prefix="novatally-build-"), "version_info.txt")
        with open(vfile, "w", encoding="utf-8") as f:
            f.write(version_info(__version__))
        extra += ["--version-file", vfile]
    windows = sys.platform == "win32"
    exe_name = "NovaTally.exe" if windows else "NovaTally"
    variants = VARIANTS if args.variant == "both" else (args.variant,)
    for variant in variants:
        dist = dist_path(variant, windows)
        # eigener Arbeitsordner je Variante, damit sich die beiden Läufe nicht in die Quere kommen
        PyInstaller.__main__.run(pyinstaller_args(variant, extra, web, sep,
                                                  os.path.join("build", variant), dist))
        out = ROOT / dist / ("NovaTally" if variant == "onedir" else "") / exe_name
        if not out.is_file():
            sys.exit(f"PyInstaller hat {out} nicht erzeugt")
        print(f"Fertig ({variant}): {out}")


if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    main()
