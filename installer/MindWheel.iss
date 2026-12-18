; MindWheel for Windows: one setup file, installed for the current user (no administrator needed).
; Built by build.ps1, which passes AppVersion, Stage (the folder to pack) and Arch (x64 or ARM64).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif

[Setup]
AppId={{6A0F4E2B-3C5D-4E8A-9B1F-7D2C8E5A4B90}
AppName=MindWheel
AppVersion={#AppVersion}
AppPublisher=MindWheel
AppPublisherURL=https://github.com/MadsLangkilde/mindwheel-windows
DefaultDirName={localappdata}\Programs\MindWheel
DefaultGroupName=MindWheel
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
#if Arch == "ARM64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.19041
OutputBaseFilename=MindWheel-Setup-{#AppVersion}-{#Arch}
SetupIconFile=..\branding\app-icons\windows\mindwheel.ico
UninstallDisplayIcon={app}\MindWheel.exe
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Put MindWheel on the desktop"; Flags: unchecked
Name: "tools"; Description: "Install what MindWheel needs and is missing (with winget)"; Check: SomethingMissing

[Files]
Source: "{#Stage}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\MindWheel"; Filename: "{app}\MindWheel.exe"
Name: "{userdesktop}\MindWheel"; Filename: "{app}\MindWheel.exe"; Tasks: desktopicon

[Run]
Filename: "winget.exe"; Parameters: "install --id Git.Git -e --silent --accept-package-agreements --accept-source-agreements"; \
  StatusMsg: "Installing Git for Windows..."; Flags: waituntilterminated; Tasks: tools; Check: NeedsGit
Filename: "winget.exe"; Parameters: "install --id Python.Python.3.12 -e --scope user --silent --accept-package-agreements --accept-source-agreements"; \
  StatusMsg: "Installing Python..."; Flags: waituntilterminated; Tasks: tools; Check: NeedsPython
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""irm https://claude.ai/install.ps1 | iex"""; \
  StatusMsg: "Installing Claude Code..."; Flags: waituntilterminated; Tasks: tools; Check: NeedsClaude
Filename: "{app}\MindWheel.exe"; Description: "Open MindWheel"; Flags: nowait postinstall skipifsilent
; An update MindWheel ran itself (silently, /UPDATE=1): open it again when done.
Filename: "{app}\MindWheel.exe"; Flags: nowait; Check: IsUpdate

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM mindwheel-engine.exe"; Flags: runhidden; RunOnceId: "StopEngine"

[Code]
function OnPath(Name: String): Boolean;
var
  Folders, Folder: String;
  P: Integer;
begin
  Result := False;
  Folders := GetEnv('PATH') + ';';
  while (not Result) and (Length(Folders) > 0) do
  begin
    P := Pos(';', Folders);
    Folder := Trim(Copy(Folders, 1, P - 1));
    Delete(Folders, 1, P);
    if (Folder <> '') and (Pos('WindowsApps', Folder) = 0) then
      Result := FileExists(AddBackslash(Folder) + Name);
  end;
end;

function NeedsGit: Boolean;
begin
  Result := not (OnPath('git.exe')
    or FileExists(ExpandConstant('{commonpf64}\Git\cmd\git.exe'))
    or FileExists(ExpandConstant('{localappdata}\Programs\Git\cmd\git.exe')));
end;

function NeedsPython: Boolean;
var
  Found: TFindRec;
begin
  Result := not (OnPath('python.exe') or OnPath('py.exe') or FileExists(ExpandConstant('{win}\py.exe')));
  if Result and FindFirst(ExpandConstant('{localappdata}\Programs\Python\Python3*'), Found) then
  begin
    Result := False;
    FindClose(Found);
  end;
end;

function NeedsClaude: Boolean;
begin
  Result := not (OnPath('claude.exe')
    or FileExists(ExpandConstant('{%USERPROFILE}\.local\bin\claude.exe'))
    or FileExists(ExpandConstant('{localappdata}\AnthropicClaude\claude.exe')));
end;

function SomethingMissing: Boolean;
begin
  Result := NeedsGit or NeedsPython or NeedsClaude;
end;

{ MindWheel updating itself starts this setup file with /VERYSILENT /UPDATE=1 and then quits. }
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:update|0}') = '1';
end;

function InitializeSetup: Boolean;
var
  Code, Waited: Integer;
begin
  { An update: wait (up to a minute) for MindWheel's window to let go of its files; it holds this mutex while it runs. }
  if IsUpdate then
  begin
    Waited := 0;
    while CheckForMutexes('MindWheel.Shell') and (Waited < 60000) do
    begin
      Sleep(250);
      Waited := Waited + 250;
    end;
  end;
  { An open MindWheel engine would keep its files locked. }
  Exec('taskkill.exe', '/F /IM mindwheel-engine.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := True;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo,
  MemoGroupInfo, MemoTasksInfo: String): String;
var
  Missing: String;
begin
  Result := MemoTasksInfo;
  Missing := '';
  if NeedsGit then Missing := Missing + Space + 'Git for Windows' + NewLine;
  if NeedsPython then Missing := Missing + Space + 'Python 3' + NewLine;
  if NeedsClaude then Missing := Missing + Space + 'Claude Code' + NewLine;
  if Missing <> '' then
    Result := Result + NewLine + NewLine + 'MindWheel needs these, which this PC doesn''t have yet:' + NewLine + Missing;
end;
