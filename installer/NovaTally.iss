; NovaTally – Installer (Inno Setup 6)
; Bauen:  tools\build_installer.ps1 (nach tools\publish_app.ps1), oder von Hand:
;         ISCC /DMyAppVersion=2.0.0 installer\NovaTally.iss              -> dist\NovaTally-Setup.exe
;           (enthält den Programmordner dist\NovaTally\ von NovaTally 2.0: NovaTally.exe, NovaTally.dll,
;            .NET-Laufzeit und Programmdateien.txt)
;         ISCC /DMyAppVersion=2.0.0 /DWebSetup installer\NovaTally.iss   -> dist\NovaTally-WebSetup.exe
;           (klein; lädt beim Installieren den neuesten NovaTally-Setup.exe von GitHub, prüft seine
;            SHA-256-Prüfsumme und führt ihn still aus – installiert wird also genau wie mit dem vollen Installer)
;         Nur für Tests: /DLatestUrl=http://127.0.0.1:8765/ /DOutputName=NovaTally-WebSetup-Test
;
; Standard: Installation nur für den aktuellen Benutzer nach %LOCALAPPDATA%\Programs\NovaTally –
; ohne Administratorrechte. Updates aus NovaTally heraus laden den neuen Installer und starten ihn mit
; /SILENT /NORESTART /STARTAPP=1 /MERGETASKS="autostart" bzw. "!autostart" (ohne Rückfragen, startet NovaTally danach
; wieder – bei Abbruch die bisherige Version). So rufen ihn NovaTally 1.x (Python) und 2.x (C#) gleich auf.
;
; Update über NovaTally 1.x: gleiche AppId, gleicher Ordner, gleiche Registry-Werte. Der Installer beendet die laufende
; Version, löscht ihre Programmdateien (_internal\ bzw. die Einzel-EXE-Reste) und legt den .NET-Programmordner ab.
; Die Daten liegen getrennt unter %APPDATA%\NovaTally und bleiben unverändert (gleiches Datenbankschema).

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif
#define MyAppName "NovaTally"
#define MyAppExe "NovaTally.exe"
#define MyAppURL "https://github.com/MrZylinder-code/NovaTally"
#define WebView2Guid "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
#define SetupName "NovaTally-Setup.exe"
; Liste der installierten Programmdateien (tools\publish_app.ps1) – das nächste Update löscht davon, was es nicht mehr gibt
#define FileList "Programmdateien.txt"
#ifndef LatestUrl
  #define LatestUrl "https://github.com/MrZylinder-code/NovaTally/releases/latest/download/"
#endif

[Setup]
AppId={{38FBF82F-2686-499D-BAED-00986B4A6DB2}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
#ifdef WebSetup
AppVerName={#MyAppName}
#else
AppVerName={#MyAppName} {#MyAppVersion}
#endif
AppPublisher=MrZylinder-code
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
VersionInfoVersion={#MyAppVersion}
VersionInfoDescription={#MyAppName} Setup
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
LicenseFile=..\LICENSE
SetupIconFile=..\dotnet\NovaTally.Server\web\icon.ico
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
OutputDir=..\dist
#if defined(OutputName)
OutputBaseFilename={#OutputName}
#elif defined(WebSetup)
OutputBaseFilename=NovaTally-WebSetup
#else
OutputBaseFilename=NovaTally-Setup
#endif
#ifdef WebSetup
; Der Web-Installer installiert selbst nichts: Er führt den heruntergeladenen NovaTally-Setup.exe aus, und der
; trägt auch den Deinstaller ein.
Uninstallable=no
#endif
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
de.TaskAutostart=Mit Windows starten (empfohlen – sonst wird nicht erfasst)
en.TaskAutostart=Start with Windows (recommended – otherwise nothing is tracked)
de.TaskDesktop=Verknüpfung auf dem Desktop anlegen
en.TaskDesktop=Create a desktop shortcut
de.TaskGroup=Optionen:
en.TaskGroup=Options:
de.RunNow=NovaTally jetzt starten
en.RunNow=Start NovaTally now
de.CheckTitle=Systemprüfung
en.CheckTitle=System check
de.CheckDesc=NovaTally prüft, ob dein PC alles Nötige mitbringt.
en.CheckDesc=NovaTally checks whether your PC has everything it needs.
de.CheckIntro=Voraussetzungen für NovaTally:
en.CheckIntro=Requirements for NovaTally:
de.Ok=erfüllt
en.Ok=OK
de.Missing=fehlt
en.Missing=missing
de.ReqWindows=Windows 10 oder 11
en.ReqWindows=Windows 10 or 11
de.Req64=64-Bit-System
en.Req64=64-bit system
de.ReqWebView=Microsoft WebView2 (für das NovaTally-Fenster)
en.ReqWebView=Microsoft WebView2 (for the NovaTally window)
de.WebViewHint=wird nach der Installation angeboten – ohne öffnet NovaTally im Browser
en.WebViewHint=will be offered after installation – without it NovaTally opens in your browser
de.ReqInternet=Internetverbindung (lädt den aktuellen NovaTally-Installer, ca. 45 MB)
en.ReqInternet=Internet connection (downloads the latest NovaTally installer, about 45 MB)
de.SetupFailed=Der heruntergeladene NovaTally-Installer ist mit einem Fehler beendet worden (%1).%n%nBitte den vollständigen Installer „NovaTally-Setup.exe“ verwenden.
en.SetupFailed=The downloaded NovaTally installer failed (%1).%n%nPlease use the full installer "NovaTally-Setup.exe".
de.DownloadFailed=Die aktuelle NovaTally-Version konnte nicht heruntergeladen werden:%n%n%1%n%nBitte Internetverbindung prüfen und erneut versuchen – oder den vollständigen Installer „NovaTally-Setup.exe“ verwenden.
en.DownloadFailed=The latest NovaTally version could not be downloaded:%n%n%1%n%nPlease check your internet connection and try again – or use the full installer "NovaTally-Setup.exe".
de.ShaInvalid=Die Prüfsummen-Datei auf GitHub ist unlesbar.
en.ShaInvalid=The checksum file on GitHub is unreadable.
de.ReqDisk=Speicherplatz: ca. 150 MB
en.ReqDisk=Disk space: about 150 MB
de.ReqAdmin=Administratorrechte: nicht nötig (Installation nur für dich)
en.ReqAdmin=Administrator rights: not required (installs for you only)
de.ReqData=Deine Spieldaten liegen getrennt unter %APPDATA%\NovaTally und bleiben bei Updates erhalten.
en.ReqData=Your play data is stored separately in %APPDATA%\NovaTally and is kept on updates.
de.WebViewAsk=Für das eigene NovaTally-Fenster wird Microsoft WebView2 benötigt. Es ist auf diesem PC nicht installiert.%n%nJetzt kostenlos von Microsoft herunterladen und installieren?%n%n(Ohne WebView2 öffnet NovaTally seine Oberfläche im Browser.)
en.WebViewAsk=The NovaTally window needs Microsoft WebView2, which is not installed on this PC.%n%nDownload and install it from Microsoft now (free)?%n%n(Without WebView2, NovaTally opens in your browser.)
de.WebViewFailed=WebView2 konnte nicht installiert werden. NovaTally öffnet seine Oberfläche dann im Browser.
en.WebViewFailed=WebView2 could not be installed. NovaTally will open in your browser instead.
de.DeleteData=Sollen auch deine erfassten Spielzeiten gelöscht werden?%n%n(%APPDATA%\NovaTally – alle Sitzungen und Einstellungen)%n%nWähle „Nein“, wenn du NovaTally später wieder installieren möchtest.
en.DeleteData=Do you also want to delete your recorded play time?%n%n(%APPDATA%\NovaTally – all sessions and settings)%n%nChoose "No" if you might reinstall NovaTally later.

[Tasks]
Name: "autostart"; Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:TaskGroup}"
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:TaskGroup}"; Flags: unchecked

; Nur im vollen Installer. Der Web-Installer installiert nichts selbst, sondern führt NovaTally-Setup.exe aus.
#ifndef WebSetup
[InstallDelete]
; Python-Programmordner von NovaTally 1.8.0 („onedir“) – ganz entfernen
Type: filesandordirs; Name: "{app}\_internal"
; Reste des Update-Buttons der früheren Einzel-EXE (bis 1.8.0)
Type: files; Name: "{app}\NovaTally.old.exe"
Type: files; Name: "{app}\NovaTally.new.exe"
; Dateien einer früheren 2.x-Version, die es nicht mehr gibt, löscht RemoveOldProgramFiles (Programmdateien.txt) – siehe [Code]

[Files]
; Programmordner von NovaTally 2.0 (.NET, self-contained): NovaTally.exe, NovaTally.dll, Laufzeit, Programmdateien.txt
Source: "..\dist\NovaTally\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Dieselbe Liste noch einmal zum Vergleichen vor dem Kopieren (RemoveOldProgramFiles)
Source: "..\dist\NovaTally\{#FileList}"; Flags: dontcopy
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Registry]
; Merker für NovaTally: installiert per Setup, Autostart-Wahl des Installers
Root: HKCU; Subkey: "Software\NovaTally"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\NovaTally"; ValueType: dword; ValueName: "InstallerAutostart"; ValueData: "1"; Tasks: autostart
Root: HKCU; Subkey: "Software\NovaTally"; ValueType: dword; ValueName: "InstallerAutostart"; ValueData: "0"; Tasks: not autostart
; Autostart – gleiches Format, das NovaTally selbst schreibt
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "NovaTally"; ValueData: """{app}\{#MyAppExe}"" --autostart"; Tasks: autostart; Flags: uninsdeletevalue

[UninstallDelete]
Type: filesandordirs; Name: "{app}\_internal"
; Reste vom Update-Button der früheren Einzel-EXE
Type: files; Name: "{app}\NovaTally.old.exe"
Type: files; Name: "{app}\NovaTally.new.exe"
#endif

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "{cm:RunNow}"; Flags: nowait postinstall skipifsilent
#ifndef WebSetup
; Update aus NovaTally heraus (/SILENT /STARTAPP=1): danach wieder starten
Filename: "{app}\{#MyAppExe}"; Flags: nowait runasoriginaluser; Check: StartAfterUpdate
#endif

[Code]
var
  InstallDone: Boolean;  { bis zum Ende installiert (ssDone) }

function IsWebView2Installed(): Boolean;
var
  V: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{#WebView2Guid}', 'pv', V) and (V <> '') and (V <> '0.0.0.0')) or
    (RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{#WebView2Guid}', 'pv', V) and (V <> '') and (V <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{#WebView2Guid}', 'pv', V) and (V <> '') and (V <> '0.0.0.0'));
end;

#ifdef WebSetup
var
  DownloadPage: TDownloadWizardPage;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

{ SHA-256 aus der .sha256-Datei des Releases lesen (64 Hexzeichen am Anfang) }
function ReadSha(): String;
var
  Raw: AnsiString;
begin
  Result := '';
  if LoadStringFromFile(ExpandConstant('{tmp}\{#SetupName}.sha256'), Raw) then
    Result := Lowercase(Copy(Trim(String(Raw)), 1, 64));
  if Length(Result) <> 64 then
    RaiseException(CustomMessage('ShaInvalid'));
end;

{ Neuesten NovaTally-Setup.exe laden – Inno Setup prüft die SHA-256-Prüfsumme und bricht bei Abweichung ab }
procedure DownloadLatest();
var
  Sha: String;
begin
  if WizardSilent() then
  begin
    DownloadTemporaryFile('{#LatestUrl}{#SetupName}.sha256', '{#SetupName}.sha256', '', nil);
    Sha := ReadSha();
    DownloadTemporaryFile('{#LatestUrl}{#SetupName}', '{#SetupName}', Sha, nil);
  end
  else
  begin
    DownloadPage.Clear;
    DownloadPage.Add('{#LatestUrl}{#SetupName}.sha256', '{#SetupName}.sha256', '');
    DownloadPage.Show;
    try
      DownloadPage.Download;
      Sha := ReadSha();
      DownloadPage.Clear;
      DownloadPage.Add('{#LatestUrl}{#SetupName}', '{#SetupName}', Sha);
      DownloadPage.Download;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

{ Den geprüften NovaTally-Setup.exe still ausführen: gleicher Ordner, gleiche Aufgaben, gleiche Rechte wie hier gewählt.
  Er beendet ein laufendes NovaTally, installiert den Programmordner und trägt den Deinstaller ein. }
function RunFullSetup(): String;
var
  Params, Tasks, SetupLog: String;
  Rc: Integer;
begin
  Result := '';
  Params := '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /DIR="' + ExpandConstant('{app}') + '" /LANG=' + ActiveLanguage();
  if IsAdminInstallMode() then
    Params := Params + ' /ALLUSERS'
  else
    Params := Params + ' /CURRENTUSER';
  if WizardIsTaskSelected('autostart') then Tasks := 'autostart' else Tasks := '!autostart';
  if WizardIsTaskSelected('desktopicon') then Tasks := Tasks + ',desktopicon' else Tasks := Tasks + ',!desktopicon';
  Params := Params + ' /MERGETASKS="' + Tasks + '"';
  { Für Tests: /SETUPLOG=<Datei> schreibt das Protokoll des heruntergeladenen Installers }
  SetupLog := ExpandConstant('{param:SETUPLOG|}');
  if SetupLog <> '' then
    Params := Params + ' /LOG="' + SetupLog + '"';
  Log('Starte ' + '{#SetupName} ' + Params);
  if not Exec(ExpandConstant('{tmp}\{#SetupName}'), Params, '', SW_SHOW, ewWaitUntilTerminated, Rc) then
    Result := FmtMessage(CustomMessage('SetupFailed'), [SysErrorMessage(Rc)])
  else if Rc <> 0 then
    Result := FmtMessage(CustomMessage('SetupFailed'), ['Code ' + IntToStr(Rc)]);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpReady then
  begin
    try
      DownloadLatest();
    except
      SuppressibleMsgBox(FmtMessage(CustomMessage('DownloadFailed'), [GetExceptionMessage()]), mbCriticalError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;
#endif

function Mark(Ok: Boolean): String;
begin
  if Ok then Result := '✓  ' else Result := '✗  ';
end;

procedure InitializeWizard();
var
  Page: TOutputMsgMemoWizardPage;
  Text: String;
  WebView: Boolean;
begin
  WebView := IsWebView2Installed();
  Text :=
    CustomMessage('CheckIntro') + #13#10#13#10 +
    Mark(True) + CustomMessage('ReqWindows') + '  (' + GetWindowsVersionString() + ')' + #13#10 +
    Mark(IsWin64()) + CustomMessage('Req64') + #13#10;
  if WebView then
    Text := Text + Mark(True) + CustomMessage('ReqWebView') + #13#10
  else
    Text := Text + Mark(False) + CustomMessage('ReqWebView') + ' – ' + CustomMessage('WebViewHint') + #13#10;
  Text := Text +
#ifdef WebSetup
    Mark(True) + CustomMessage('ReqInternet') + #13#10 +
#endif
    Mark(True) + CustomMessage('ReqDisk') + #13#10 +
    Mark(True) + CustomMessage('ReqAdmin') + #13#10#13#10 +
    CustomMessage('ReqData');
  Page := CreateOutputMsgMemoPage(wpWelcome, CustomMessage('CheckTitle'), CustomMessage('CheckDesc'), '', Text);
#ifdef WebSetup
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), @OnDownloadProgress);
#endif
end;

{ Laufendes NovaTally sauber beenden (speichert die aktuelle Sitzung), notfalls hart – aber nur Prozesse aus diesem
  Programmordner (auch 1.x: Einzel-EXE mit zwei Prozessen, Python-Programmordner). Eine NovaTally.exe anderswo
  (z. B. eine portable Kopie) bleibt unberührt. „--quit“ erreicht die Instanz des Kontos, unter dem das Setup läuft
  (ab 2.3.2 über Sperrdatei und Schlüssel im Datenordner). Läuft das Setup unter einem anderen Konto (als Administrator),
  bleibt für die Instanz der angemeldeten Person nur das harte Beenden; ihre Sitzung endet dann am letzten Zeitstempel. }
function GetLongPathName(ShortPath: String; LongPath: String; Size: Cardinal): Cardinal;
  external 'GetLongPathNameW@kernel32.dll stdcall';

{ Ordner in Langform (Windows meldet Prozesspfade lang, der Installationsordner kann eine 8.3-Kurzform wie C:\PROGRA~1 sein),
  mit \ am Ende und für einen PowerShell-Text in einfachen Anführungszeichen }
function PsDir(Dir: String): String;
var
  Buf: String;
  N: Cardinal;
begin
  SetLength(Buf, 1024);
  N := GetLongPathName(Dir, Buf, 1024);
  if (N > 0) and (N < 1024) then
    Dir := Copy(Buf, 1, N);
  Result := AddBackslash(Dir);
  StringChangeEx(Result, '''', '''''', True);
end;

procedure StopRunningApp();
var
  Rc: Integer;
  Exe, Dir, Cmd: String;
begin
  Dir := ExpandConstant('{app}');
  Exe := Dir + '\{#MyAppExe}';
  if FileExists(Exe) then
    Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Rc);
  Cmd := 'Get-Process -Name NovaTally -ErrorAction SilentlyContinue | ' +
         'Where-Object { $_.Path -and $_.Path.StartsWith(''' + PsDir(Dir) + ''', [StringComparison]::OrdinalIgnoreCase) } | ' +
         'Stop-Process -Force -ErrorAction SilentlyContinue';
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
       '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "' + Cmd + '"', '', SW_HIDE, ewWaitUntilTerminated, Rc);
  { Zeit zum Freigeben der Programmdateien, bevor sie ersetzt werden }
  Sleep(1500);
end;

#ifndef WebSetup
{ Eintrag aus Programmdateien.txt: relativer Pfad mit \, leer für Kommentare und alles, was aus dem Ordner führt }
function ListEntry(Line: String): String;
begin
  Result := Trim(Line);
  StringChangeEx(Result, '/', '\', True);
  if (Result = '') or (Copy(Result, 1, 1) = '#') or (Copy(Result, 1, 1) = '\') or (Pos(':', Result) > 0) or (Pos('..', Result) > 0) then
    Result := '';
end;

{ Programmdateien einer früheren 2.x-Version löschen, die es in der neuen Version nicht mehr gibt (alte Liste aus
  dem Programmordner, neue aus diesem Installer), damit keine veralteten Bibliotheken liegen bleiben. Dateien, die es weiter gibt,
  überschreibt Setup danach – bricht das Update ab, bleibt die bisherige Version also startfähig. Nur Dateien aus der
  Liste, nie andere Dateien im Ordner; Daten liegen ohnehin unter %APPDATA%\NovaTally. Danach leere Unterordner
  entfernen. }
procedure RemoveOldProgramFiles();
var
  Lines, NewLines: TArrayOfString;
  I: Integer;
  Base, Rel, Dir, Keep: String;
begin
  Base := AddBackslash(ExpandConstant('{app}'));
  if not LoadStringsFromFile(Base + '{#FileList}', Lines) then
    Exit;
  ExtractTemporaryFile('{#FileList}');
  if not LoadStringsFromFile(ExpandConstant('{tmp}\{#FileList}'), NewLines) then
    RaiseException('Programmdateien.txt fehlt im Installer');
  Keep := '|';
  for I := 0 to GetArrayLength(NewLines) - 1 do
    Keep := Keep + Lowercase(ListEntry(NewLines[I])) + '|';
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Rel := ListEntry(Lines[I]);
    if (Rel = '') or (Pos('|' + Lowercase(Rel) + '|', Keep) > 0) then
      Continue;
    if FileExists(Base + Rel) and not DeleteFile(Base + Rel) then
      Log('Konnte alte Programmdatei nicht löschen: ' + Rel);
    Dir := ExtractFileDir(Base + Rel);
    while (Length(Dir) > Length(Base)) and RemoveDir(Dir) do
      Dir := ExtractFileDir(Dir);
  end;
end;
#endif

{ Update aus NovaTally heraus: NovaTally startet den Installer mit /SILENT /STARTAPP=1 }
function StartAfterUpdate(): Boolean;
begin
  Result := WizardSilent() and (ExpandConstant('{param:STARTAPP|0}') = '1');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
#ifdef WebSetup
  { Rückfall, falls der Download noch nicht passiert ist (z. B. bei stiller Installation) }
  if not FileExists(ExpandConstant('{tmp}\{#SetupName}')) then
  try
    DownloadLatest();
  except
    Result := FmtMessage(CustomMessage('DownloadFailed'), [GetExceptionMessage()]);
    Exit;
  end;
  StopRunningApp();
  Result := RunFullSetup();
#else
  StopRunningApp();
#endif
end;

procedure InstallWebView2();
var
  Rc: Integer;
begin
  try
    DownloadTemporaryFile('https://go.microsoft.com/fwlink/p/?LinkId=2124703', 'MicrosoftEdgeWebview2Setup.exe', '', nil);
    if not Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install', '', SW_SHOW, ewWaitUntilTerminated, Rc) or (Rc <> 0) then
      MsgBox(CustomMessage('WebViewFailed'), mbInformation, MB_OK);
  except
    MsgBox(CustomMessage('WebViewFailed'), mbInformation, MB_OK);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
#ifndef WebSetup
  if CurStep = ssInstall then
    RemoveOldProgramFiles();
#endif
  if CurStep = ssDone then
    InstallDone := True;
  if CurStep = ssPostInstall then
  begin
#ifndef WebSetup
    { Der Installer entscheidet über den Autostart – auch wenn NovaTally ihn früher selbst eingetragen hat }
    if not WizardIsTaskSelected('autostart') then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'NovaTally');
#endif
    if (not WizardSilent()) and (not IsWebView2Installed()) then
      if MsgBox(CustomMessage('WebViewAsk'), mbConfirmation, MB_YESNO) = IDYES then
        InstallWebView2();
  end;
end;

{ Stilles Update aus NovaTally gescheitert oder abgebrochen: NovaTally hat sich schon beendet. Die bisherige
  Version wieder starten, damit weiter erfasst wird (Fehlermeldungen zeigt Setup selbst, /SILENT unterdrückt sie nicht). }
procedure DeinitializeSetup();
var
  Exe: String;
  Rc: Integer;
begin
  if InstallDone or not StartAfterUpdate() then
    Exit;
  try
    Exe := ExpandConstant('{app}\{#MyAppExe}');
    if FileExists(Exe) then
      ExecAsOriginalUser(Exe, '', '', SW_SHOWNORMAL, ewNoWait, Rc);
  except
    // Installationsordner steht noch nicht fest - nichts zu starten
  end;
end;

function InitializeUninstall(): Boolean;
begin
  StopRunningApp();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'NovaTally');
    { Zwischenspeicher des NovaTally-Fensters (WebView2) – keine Spieldaten }
    DelTree(ExpandConstant('{userappdata}\NovaTally\webview'), True, True, True);
    if SuppressibleMsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(ExpandConstant('{userappdata}\NovaTally'), True, True, True);
  end;
end;
