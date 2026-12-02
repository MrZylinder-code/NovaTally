# Installiert PyInstaller aus dem Quellcode und kompiliert dabei den Starter (Bootloader) selbst.
#
# Warum: Der mitgelieferte Starter steckt auch in vielen Schadprogrammen. Der Microsoft Defender erkennt
# NovaTally.exe deshalb manchmal faelschlich als Trojaner (z. B. "Trojan:Win32/Bearfoos.A!ml"). Ein selbst
# kompilierter Starter senkt die Zahl solcher Fehlalarme deutlich. Braucht einen C-Compiler (Visual Studio
# Build Tools); auf den GitHub-Runnern ist er vorhanden.
#
# Aufruf (im Projektordner):  ./tools/install_pyinstaller.ps1
$ErrorActionPreference = "Stop"
$env:PYINSTALLER_COMPILE_BOOTLOADER = "1"
# --force-reinstall: Ein schon installiertes PyInstaller (z. B. aus build.bat) wuerde sonst einfach behalten
python -m pip install --disable-pip-version-check -q --upgrade --force-reinstall --no-binary pyinstaller --no-cache-dir pyinstaller
if ($LASTEXITCODE -ne 0) { throw "PyInstaller konnte nicht aus dem Quellcode installiert werden" }

# Pruefen, dass der Starter wirklich selbst gebaut wurde: Er muss sich vom Starter im offiziellen Wheel unterscheiden
$version = python -c "import PyInstaller; print(PyInstaller.__version__)"
$pkg = python -c "import os, PyInstaller; print(os.path.dirname(PyInstaller.__file__))"
$starter = Get-ChildItem -Path (Join-Path $pkg "bootloader") -Recurse -Filter "runw.exe" |
  Where-Object { $_.FullName -match "Windows-64bit-intel" } | Select-Object -First 1
if (-not $starter) { throw "Kein Starter (Windows-64bit-intel\runw.exe) im PyInstaller-Paket gefunden" }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("pyi-wheel-" + [guid]::NewGuid())
python -m pip download --disable-pip-version-check -q --no-deps --only-binary :all: --dest $tmp "pyinstaller==$version"
if ($LASTEXITCODE -ne 0) { throw "Offizielles PyInstaller-Wheel $version zum Vergleich nicht ladbar" }
$wheel = Get-ChildItem $tmp -Filter "*.whl" | Select-Object -First 1
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($wheel.FullName)
try {
  $entry = $zip.Entries | Where-Object { $_.FullName -match "Windows-64bit-intel/runw\.exe$" } | Select-Object -First 1
  if (-not $entry) { throw "runw.exe nicht im offiziellen Wheel gefunden" }
  $official = Join-Path $tmp "runw-offiziell.exe"
  [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $official)
} finally { $zip.Dispose() }

$ours = (Get-FileHash $starter.FullName -Algorithm SHA256).Hash
$theirs = (Get-FileHash $official -Algorithm SHA256).Hash
Remove-Item -Recurse -Force $tmp
if ($ours -eq $theirs) { throw "Der Starter ist identisch mit dem offiziellen - er wurde nicht selbst kompiliert" }
Write-Host "PyInstaller $version mit selbst kompiliertem Starter ($($starter.FullName))"
