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

[Setup]
AppId={{6B0E8F4C-2E7B-4F1D-9C61-5A3D2E1F7A90}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppName}
; Per-user install: every tweak lives in HKCU, so no admin rights are needed.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#MyAppName}
DisableDirPage=auto
; Same AppId as the builds released as "ShellRevive", so this upgrades them; but install to the new folder.
UsePreviousAppDir=no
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

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Leftovers of the builds released as "ShellRevive" (same AppId, old folder and shortcut).
Type: filesandordirs; Name: "{localappdata}\Programs\ShellRevive"
Type: files; Name: "{userprograms}\ShellRevive Settings.lnk"

[Icons]
Name: "{userprograms}\{#MyAppName} Settings"; Filename: "{app}\{#MyAppExe}"; Parameters: "--settings"

[Run]
Filename: "{app}\{#MyAppExe}"; Parameters: "--settings"; Description: "Start {#MyAppName} and open its settings"; Flags: nowait postinstall skipifsilent
; Silent installs (e.g. updates) closed the running copy in PrepareToInstall: start it again.
Filename: "{app}\{#MyAppExe}"; Flags: nowait skipifnotsilent

[UninstallRun]
; Put every Windows setting EzShell changed back the way it was, and remove autostart.
Filename: "{app}\{#MyAppExe}"; Parameters: "--restore"; Flags: waituntilterminated runhidden; RunOnceId: "RestoreDefaults"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
// Ask a running copy to quit before files are replaced.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  ExistingExe: String;
begin
  ExistingExe := ExpandConstant('{app}\{#MyAppExe}');
  if FileExists(ExistingExe) then
    Exec(ExistingExe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  // Same for a copy installed under the old name.
  ExistingExe := ExpandConstant('{localappdata}\Programs\ShellRevive\ShellRevive.exe');
  if FileExists(ExistingExe) then
    Exec(ExistingExe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;

// After uninstalling, offer to delete settings, logs and the tweak backup in %AppData%\EzShell.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{userappdata}\EzShell');
    if DirExists(DataDir) and not UninstallSilent() then
      if MsgBox('Also delete your EzShell settings and logs?', mbConfirmation, MB_YESNO) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
