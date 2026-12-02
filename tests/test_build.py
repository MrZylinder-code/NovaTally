"""Tests für den EXE-Bau (tools/build_exe.py) – laufen ohne PyInstaller."""

import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
sys.path.insert(0, str(ROOT))

from build_exe import CONTENTS_DIR, dist_path, pyinstaller_args, version_info  # noqa: E402
from novatally import __version__  # noqa: E402

NAMES = ["VSVersionInfo", "FixedFileInfo", "StringFileInfo", "StringTable", "StringStruct", "VarFileInfo", "VarStruct"]


def parse(text):
    """Wie PyInstaller: die Versionsdatei als Python-Ausdruck auswerten (hier mit Platzhalter-Klassen)."""
    found = {}

    def maker(name):
        def make(*args, **kwargs):
            found.setdefault(name, []).append((args, kwargs))
            return name
        return make
    eval(text, {n: maker(n) for n in NAMES})  # noqa: S307 – eigener, fest erzeugter Text
    return found


class VersionInfoTest(unittest.TestCase):
    def test_aktuelle_version(self):
        found = parse(version_info(__version__))
        ffi = found["FixedFileInfo"][0][1]
        self.assertEqual(len(ffi["filevers"]), 4)
        self.assertEqual(".".join(map(str, ffi["filevers"][:3])), __version__)
        strings = dict(a for a, _ in found["StringStruct"])
        self.assertEqual(strings["ProductName"], "NovaTally")
        self.assertEqual(strings["ProductVersion"], __version__)
        self.assertEqual(strings["OriginalFilename"], "NovaTally.exe")
        self.assertTrue(all(ord(c) < 128 for v in strings.values() for c in v))  # unabhängig von der Kodierung

    def test_kurze_und_lange_versionen(self):
        self.assertEqual(parse(version_info("2.0"))["FixedFileInfo"][0][1]["filevers"], (2, 0, 0, 0))
        self.assertEqual(parse(version_info("1.2.3.4.5"))["FixedFileInfo"][0][1]["filevers"], (1, 2, 3, 4))


class VariantenTest(unittest.TestCase):
    def args(self, variant):
        return pyinstaller_args(variant, ["--version-file", "v.txt"], "novatally/web", ";", "build/" + variant, "dist")

    def test_onedir_mit_festem_unterordner(self):
        a = self.args("onedir")
        self.assertIn("--onedir", a)
        self.assertNotIn("--onefile", a)
        # NovaTally erkennt eine Ordner-Installation an diesem Unterordner (updater.is_onedir)
        self.assertEqual(a[a.index("--contents-directory") + 1], CONTENTS_DIR)
        self.assertEqual(CONTENTS_DIR, "_internal")

    def test_onefile_bleibt(self):
        a = self.args("onefile")
        self.assertIn("--onefile", a)
        self.assertNotIn("--onedir", a)
        self.assertNotIn("--contents-directory", a)

    def test_gleiche_grundeinstellungen(self):
        one, folder = self.args("onefile"), self.args("onedir")
        self.assertIn("--noconsole", one)
        self.assertIn("--noconsole", folder)
        for flag in ("--version-file", "--icon", "--add-data", "--collect-data", "--name"):
            self.assertEqual(one[one.index(flag) + 1], folder[folder.index(flag) + 1])
        # Pfade absolut, weil die .spec-Datei im Arbeitsordner liegt und PyInstaller relativ zu ihr auflöst
        self.assertTrue(Path(one[one.index("--icon") + 1]).is_absolute())
        self.assertTrue(Path(one[-1]).is_absolute())
        self.assertTrue(one[one.index("--add-data") + 1].endswith(";novatally/web"))
        self.assertEqual(one[one.index("--workpath") + 1], "build/onefile")
        self.assertEqual(folder[folder.index("--workpath") + 1], "build/onedir")

    def test_unbekannte_variante(self):
        with self.assertRaises(ValueError):
            self.args("zip")

    def test_ablage(self):
        self.assertEqual(dist_path("onedir", True), "dist")
        self.assertEqual(dist_path("onefile", True), "dist")
        self.assertNotEqual(dist_path("onefile", False), "dist")  # sonst Namenskonflikt mit dem Ordner dist/NovaTally


if __name__ == "__main__":
    unittest.main()
