"""Baut dist/NovaTally.exe mit PyInstaller.

Einzige Stelle mit den PyInstaller-Optionen – genutzt von build.bat und den GitHub-Workflows.
Aufruf (im Projektordner, mit installiertem PyInstaller):  python tools/build_exe.py
"""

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


def main():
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
    PyInstaller.__main__.run([
        *extra,
        "--noconfirm", "--clean", "--log-level", "WARN",
        "--noconsole", "--onefile", "--name", "NovaTally",
        "--icon", os.path.join(web, "icon.ico"),
        "--add-data", f"{web}{sep}{web}",
        "--hidden-import", "pystray._win32",
        # Stammzertifikate für die Update-Suche (falls Windows sie noch nicht kennt)
        "--collect-data", "certifi",
        "NovaTally.pyw",
    ])
    exe = ROOT / "dist" / ("NovaTally.exe" if sys.platform == "win32" else "NovaTally")
    print(f"Fertig: {exe}")


if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    main()
