; Inno Setup script for EzShell.
; Build: iscc /DMyAppVersion=0.1.0 /DPublishDir=..\out\publish installer\EzShell.iss

#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\out\publish"
#endif

#define MyAppName "EzShell"
#define MyAppExe "EzShell.exe"
#define MyAppGuid "6B0E8F4C-2E7B-4F1D-9C61-5A3D2E1F7A90"

[Setup]
AppId={{{#MyAppGuid}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppName}
; Per-user install: every tweak lives in HKCU, so no admin rights are needed.
PrivilegesRequired=lowest
; New installs always go to %LocalAppData%\Programs\EzShell. Earlier versions let people pick a folder; those
; copies are updated where they are (see InstallDir below). The in-app updater also passes /DIR, which Setup
; honors although the page is off.
DefaultDirName={code:InstallDir}
DisableDirPage=yes
; Same AppId as the builds released as "ShellRevive", so this upgrades them; but install to the new folder.
UsePreviousAppDir=no
; Start a new uninstall log each time. The default (append) would keep the entry of earlier versions that deleted
; the whole install folder, including files that were never EzShell's. [InstallDelete] and [UninstallDelete]
; clean up what the shorter log no longer knows about.
UninstallLogMode=overwrite
DisableProgramGroupPage=yes
DefaultGroupName={#MyAppName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir=Output
OutputBaseFilename=EzShell-Setup-{#MyAppVersion}
SetupIconFile=..\src\EzShell\Assets\EzShell.ico
UninstallDisplayIcon={app}\{#MyAppExe}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Dirs]
; Without this, uninstalling after an update leaves the empty folder behind: this uninstall log didn't create it.
Name: "{app}"; Flags: uninsalwaysuninstall

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Leftovers of the builds released as "ShellRevive" (same AppId, old folder and shortcut).
Type: filesandordirs; Name: "{localappdata}\Programs\ShellRevive"
Type: files; Name: "{userprograms}\ShellRevive Settings.lnk"
; The one .NET runtime file with a version in its name: each runtime update would leave the old one behind.
; Other files a newer runtime dropped are never loaded (EzShell.deps.json lists what is).
Type: files; Name: "{app}\mscordaccore_amd64_amd64_*.dll"

[Icons]
Name: "{userprograms}\{#MyAppName} Settings"; Filename: "{app}\{#MyAppExe}"; Parameters: "--settings"

[Run]
Filename: "{app}\{#MyAppExe}"; Parameters: "--settings"; Description: "Start {#MyAppName} and open its settings"; Flags: nowait postinstall skipifsilent
; Silent installs (e.g. updates) closed the running copy in PrepareToInstall: start it again.
Filename: "{app}\{#MyAppExe}"; Flags: nowait skipifnotsilent

[UninstallDelete]
; Leftover .NET files of older versions, only in the folder that is EzShell's own.
Type: files; Name: "{localappdata}\Programs\{#MyAppName}\*.dll"
; Installers downloaded by the in-app updater.
Type: filesandordirs; Name: "{localappdata}\EzShell\Updates"
Type: dirifempty; Name: "{localappdata}\EzShell"

[Code]
const
  EVENT_MODIFY_STATE = $0002;

function OpenEvent(DesiredAccess: LongWord; InheritHandle: BOOL; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall setuponly';
function SetEvent(Handle: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall setuponly';
function CloseHandle(Handle: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall setuponly';

// The folder of the installed copy if there is one, else the default. Not UsePreviousAppDir, because that would
// also pick the folder of a build released as "ShellRevive".
function InstallDir(Param: String): String;
var
  Previous: String;
begin
  Result := ExpandConstant('{localappdata}\Programs\{#MyAppName}');
  if RegQueryStringValue(HKEY_CURRENT_USER,
      'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + '{' + '{#MyAppGuid}' + '}_is1',
      'Inno Setup: App Path', Previous) then
    if FileExists(AddBackslash(Previous) + '{#MyAppExe}') then
      Result := Previous;
end;

// Asks a running copy to quit before files are replaced. Uses the event EzShell.exe --exit sets (App.xaml.cs), so
// it also reaches a portable copy or one installed in another folder.
procedure CloseRunningCopy;
var
  ExitEvent: THandle;
  I: Integer;
begin
  ExitEvent := OpenEvent(EVENT_MODIFY_STATE, False, 'Local\EzShell.Exit');
  if ExitEvent = 0 then
    Exit;
  SetEvent(ExitEvent);
  CloseHandle(ExitEvent);
  // It may first finish an Explorer restart. If it still runs after this, CloseApplications deals with it.
  for I := 1 to 150 do
  begin
    if not CheckForMutexes('Local\EzShell.SingleInstance') then
      Exit;
    Sleep(200);
  end;
  Log('EzShell is still running');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  OldExe: String;
begin
  CloseRunningCopy;
  // Same for a copy installed under the old name.
  OldExe := ExpandConstant('{localappdata}\Programs\ShellRevive\ShellRevive.exe');
  if FileExists(OldExe) then
    Exec(OldExe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;

var
  Restored: Boolean;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  ResultCode: Integer;
begin
  // Put every Windows setting EzShell changed back the way it was, and remove autostart. Here rather than in
  // [UninstallRun], which can't tell whether it worked.
  if CurUninstallStep = usUninstall then
  begin
    Restored := Exec(ExpandConstant('{app}\{#MyAppExe}'), '--restore', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if ResultCode <> 0 then
      Restored := False;
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{userappdata}\EzShell');
    if DirExists(DataDir) and not UninstallSilent() then
    begin
      // The data folder holds the original values, the only way left to put them back.
      if not Restored then
        MsgBox('Some Windows settings that EzShell changed could not be put back.' + #13#10#13#10 +
          'Your EzShell settings and the saved original values were kept in:' + #13#10 + DataDir + #13#10#13#10 +
          'To try again, install EzShell and uninstall it once more.', mbInformation, MB_OK)
      else if MsgBox('Also delete your EzShell settings and logs?', mbConfirmation, MB_YESNO) = IDYES then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;
