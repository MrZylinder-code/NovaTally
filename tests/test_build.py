"""Tests für den EXE-Bau (tools/build_exe.py) – laufen ohne PyInstaller."""

import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
sys.path.insert(0, str(ROOT))

from build_exe import version_info  # noqa: E402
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


if __name__ == "__main__":
    unittest.main()
