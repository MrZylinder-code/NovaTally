@echo off
setlocal
cd /d "%~dp0"
title NovaTally bauen
echo.
echo  =============================================
echo   NovaTally - baut den Programmordner dist\NovaTally\
echo  =============================================
echo.

rem --- .NET SDK suchen ---
dotnet --list-sdks 2>nul | findstr /B "10." >nul
if errorlevel 1 (
  echo FEHLER: Das .NET 10 SDK wurde nicht gefunden.
  echo Bitte von https://dotnet.microsoft.com/download/dotnet/10.0 installieren ^(SDK, Windows x64^).
  goto :fehler
)

rem --- Laeuft NovaTally noch? Dann koennen die Dateien nicht ueberschrieben werden ---
tasklist /FI "IMAGENAME eq NovaTally.exe" 2>nul | find /I "NovaTally.exe" >nul
if not errorlevel 1 (
  echo NovaTally laeuft gerade. Bitte erst ueber das Tray-Symbol beenden.
  goto :fehler
)

echo [1/2] NovaTally bauen - Programmordner dist\NovaTally\ (dauert 1-2 Minuten) ...
powershell -NoProfile -ExecutionPolicy Bypass -File tools\publish_app.ps1 || goto :fehler

rem --- Optional: Installer bauen, wenn Inno Setup installiert ist ---
set "ISCC="
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if exist "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if defined ISCC (
  echo [2/2] Installer bauen ...
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\build_installer.ps1 || goto :fehler
) else (
  echo [2/2] Hinweis: Inno Setup nicht gefunden - es wird nur der Programmordner gebaut ^(Installer optional^).
)

echo.
echo  Fertig!
echo   Programmordner: %CD%\dist\NovaTally\  (NovaTally.exe darin nur zusammen mit den Dateien daneben verwenden)
if defined ISCC echo   Installer:      %CD%\dist\NovaTally-Setup.exe
echo.
start "" explorer "%CD%\dist"
pause
exit /b 0

:fehler
echo.
echo  Der Bau ist fehlgeschlagen. Die Meldungen oben zeigen den Grund.
pause
exit /b 1
