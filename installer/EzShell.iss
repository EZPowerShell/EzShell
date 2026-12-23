; Inno Setup script for EzShell.
; Build: iscc /DMyAppVersion=0.2.0 /DPublishDir=..\out\publish installer\EzShell.iss

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0-local"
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
; Never append to the uninstall log of an older version: the 0.1.x logs say "delete the whole install folder",
; which would take the user's own files with it if they picked a folder of theirs. What only an older version
; installed is removed in CurStepChanged instead.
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
; Without the flag an update wouldn't record the folder (it's already there). Uninstalling removes it only if empty.
Name: "{app}"; Flags: uninsalwaysuninstall

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Leftovers of the builds released as "ShellRevive" (same AppId, old folder and shortcut).
Type: filesandordirs; Name: "{localappdata}\Programs\ShellRevive"
Type: files; Name: "{userprograms}\ShellRevive Settings.lnk"
; The one .NET file with a version number in its name, so every .NET update used to leave one more behind.
Type: files; Name: "{app}\mscordaccore_amd64_amd64_*.dll"

[Icons]
Name: "{userprograms}\{#MyAppName} Settings"; Filename: "{app}\{#MyAppExe}"; Parameters: "--settings"

[Run]
Filename: "{app}\{#MyAppExe}"; Parameters: "--settings"; Description: "Start {#MyAppName} and open its settings"; Flags: nowait postinstall skipifsilent
; Silent installs (e.g. updates) closed the running copy in PrepareToInstall: start it again.
Filename: "{app}\{#MyAppExe}"; Flags: nowait skipifnotsilent

[UninstallDelete]
; Downloads of the in-app updater. Never list {app} here: it can hold files that aren't EzShell's.
Type: filesandordirs; Name: "{localappdata}\EzShell\Updates"
Type: dirifempty; Name: "{localappdata}\EzShell"

[Code]
var
  ExistingExe: String;       // the copy being updated, if there is one
  OldFiles: TStringList;     // .NET and EzShell files of that copy
  Installed, RestoreFailed: Boolean;

function OldNameDir: String;
begin
  Result := ExpandConstant('{localappdata}\Programs\ShellRevive');
end;

// Updates go where EzShell is now. The builds released as "ShellRevive" have the same AppId: those move to
// EzShell's own folder.
procedure InitializeWizard();
begin
  if (CompareText(RemoveBackslashUnlessRoot(WizardForm.PrevAppDir), OldNameDir) = 0) and
     (CompareText(WizardForm.DirEdit.Text, WizardForm.PrevAppDir) = 0) then
    WizardForm.DirEdit.Text := ExpandConstant('{localappdata}\Programs\{#MyAppName}');
end;

// The .dll files listed in EzShell.deps.json, which .NET writes with one name per line.
function PayloadFiles(Dir: String): TStringList;
var
  Lines: TArrayOfString;
  I: Integer;
  Name: String;
begin
  Result := TStringList.Create;
  if not LoadStringsFromFile(AddBackslash(Dir) + 'EzShell.deps.json', Lines) then Exit;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Name := Trim(Lines[I]);
    if Copy(Name, 1, 1) <> '"' then Continue;
    Delete(Name, 1, 1);
    Name := Copy(Name, 1, Pos('"', Name) - 1);
    if (CompareText(ExtractFileExt(Name), '.dll') = 0) and (Pos('/', Name) = 0) and (Pos('\', Name) = 0) then
      Result.Add(Name);
  end;
end;

function IsLocked(Path: String): Boolean;
var
  Stream: TFileStream;
begin
  Result := False;
  if not FileExists(Path) then Exit;
  try
    Stream := TFileStream.Create(Path, fmOpenReadWrite or fmShareExclusive);
    Stream.Free;
  except
    Result := True;
  end;
end;

// Waits up to ten seconds (antivirus lets go of a file within moments). Returns the file still in use, or ''.
function FindLockedFile: String;
var
  I, Attempt: Integer;
  Dir: String;
begin
  Dir := ExtractFilePath(ExistingExe);
  for Attempt := 1 to 20 do
  begin
    Result := '';
    if IsLocked(ExistingExe) then Result := ExistingExe;
    for I := 0 to OldFiles.Count - 1 do
      if (Result = '') and IsLocked(Dir + OldFiles[I]) then Result := Dir + OldFiles[I];
    if Result = '' then Exit;
    Sleep(500);
  end;
end;

// Ask a running copy to quit before files are replaced.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  OldNameExe: String;
begin
  ExistingExe := ExpandConstant('{app}\{#MyAppExe}');
  if FileExists(ExistingExe) then
    Exec(ExistingExe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
  else
    ExistingExe := '';
  OldFiles := PayloadFiles(ExpandConstant('{app}'));
  // Same for a copy installed under the old name.
  OldNameExe := AddBackslash(OldNameDir) + 'ShellRevive.exe';
  if FileExists(OldNameExe) then
    Exec(OldNameExe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Locked: String;
  NewFiles: TStringList;
  I: Integer;
begin
  if (CurStep = ssInstall) and (ExistingExe <> '') and WizardSilent() then
  begin
    // Setup can't put replaced files back, so a file in use would leave a mix of two versions. Nobody is there
    // to choose Retry in a silent update: stop while the old version is still whole.
    Locked := FindLockedFile;
    if Locked <> '' then
    begin
      Log('Still in use, so nothing was changed: ' + Locked);
      Abort;
    end;
  end;

  if CurStep = ssPostInstall then
  begin
    Installed := True;
    // Remove what the previous version had and this one doesn't.
    NewFiles := PayloadFiles(ExpandConstant('{app}'));
    if NewFiles.Count > 0 then
      for I := 0 to OldFiles.Count - 1 do
        if NewFiles.IndexOf(OldFiles[I]) < 0 then
          DeleteFile(ExpandConstant('{app}\') + OldFiles[I]);
    NewFiles.Free;
  end;
end;

// A silent update that failed closed the running copy: start it again, or the classic menu would be gone.
procedure DeinitializeSetup();
var
  ResultCode: Integer;
begin
  if (ExistingExe <> '') and not Installed and WizardSilent() then
    Exec(ExistingExe, '', '', SW_SHOW, ewNoWait, ResultCode);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  DataDir: String;
begin
  // Put every Windows setting EzShell changed back the way it was, and remove autostart.
  // Not in [UninstallRun], because that can't tell whether it worked.
  if CurUninstallStep = usUninstall then
  begin
    RestoreFailed := not Exec(ExpandConstant('{app}\{#MyAppExe}'), '--restore', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
      or (ResultCode <> 0);
    if RestoreFailed then Log('EzShell --restore failed: some Windows settings may still be changed');
  end;

  // Afterwards, offer to delete settings, logs and the saved Windows values in %AppData%\EzShell. Those values
  // are the only way back if restoring them failed, so then they stay.
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent() then
  begin
    DataDir := ExpandConstant('{userappdata}\EzShell');
    if RestoreFailed then
      MsgBox('EzShell couldn''t put back every Windows setting it changed.' + #13#10#13#10 +
        'To try again, install EzShell and choose Advanced > Restore all Windows defaults. ' +
        'Your EzShell settings folder was kept for that.', mbError, MB_OK)
    else if DirExists(DataDir) then
      if MsgBox('Also delete your EzShell settings and logs?', mbConfirmation, MB_YESNO) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
