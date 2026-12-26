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
; Holds the old version's files during an update. Inside {app}, so moving them there is only a rename.
#define OldVersionFolder "EzShell previous version"
; A file in there until the update is complete. If it's still there later, the update was cut off (a power cut).
#define UpdatingMarker "Update in progress"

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
; installed is removed by SetOldVersionAside instead.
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
; SetOldVersionAside asks for that, before Setup would get to closing anything.
CloseApplications=no
; Two at once would take each other's files away.
SetupMutex=EzShellSetup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Dirs]
; Without the flag an update wouldn't record the folder (it's already there). Uninstalling removes it only if empty.
Name: "{app}"; Flags: uninsalwaysuninstall

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#MyAppName} Settings"; Filename: "{app}\{#MyAppExe}"; Parameters: "--settings"

[Run]
Filename: "{app}\{#MyAppExe}"; Parameters: "--settings"; Description: "Start {#MyAppName} and open its settings"; Flags: nowait postinstall skipifsilent
; Silent installs (e.g. updates) closed the running copy in PrepareToInstall: start it again.
Filename: "{app}\{#MyAppExe}"; Flags: nowait skipifnotsilent

[UninstallDelete]
; Only there if an update was cut off, or if another program was still using one of the old files.
Type: filesandordirs; Name: "{app}\{#OldVersionFolder}"
; Downloads of the in-app updater. Never list {app} here: it can hold files that aren't EzShell's.
Type: filesandordirs; Name: "{localappdata}\EzShell\Updates"
Type: dirifempty; Name: "{localappdata}\EzShell"

[Code]
var
  ExistingExe: String;       // the copy being updated, if there is one
  OldFiles: TStringList;     // the .dll files of that copy
  SetAside: TStringList;     // its files that are in OldVersionDir now
  Installed, RestoreFailed: Boolean;
  WasRunning: Boolean;       // a copy was running before Setup asked it to quit

function OpenEvent(Access: LongWord; Inherit: BOOL; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall setuponly';
function SetEvent(Event: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall setuponly';
function CloseHandle(Handle: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall setuponly';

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

// The files this installer puts into the folder (not those in subfolders). The compiler writes a line for each here.
#define FindHandle
#define FindResult
#define FileCount 0
#sub AddFile
  Result.Add('{#FindGetFileName(FindHandle)}');
  #define public FileCount FileCount + 1
#endsub
function PayloadFiles: TStringList;
begin
  Result := TStringList.Create;
#for {FindHandle = FindResult = FindFirst(PublishDir + "\*", 0); FindResult; FindResult = FindNext(FindHandle)} AddFile
end;
#if FileCount == 0
  #error There are no files in PublishDir
#endif

// The .dll files listed in an installed copy's EzShell.deps.json, which .NET writes with one name per line.
function FilesInDepsJson(Dir: String): TStringList;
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

function OldVersionDir: String;
begin
  Result := ExpandConstant('{app}\{#OldVersionFolder}\');
end;

// Moves these files from {app} to OldVersionDir, but none while one of them is in use. Waits up to ten seconds
// (antivirus lets go of a file within moments). Returns the file still in use, or ''.
function MoveToOldVersionDir(Files: TStringList): String;
var
  Dir: String;
  I, Attempt: Integer;
begin
  Dir := ExpandConstant('{app}\');
  for Attempt := 1 to 20 do
  begin
    Result := '';
    for I := 0 to Files.Count - 1 do
      if (Result = '') and IsLocked(Dir + Files[I]) then Result := Files[I];
    // Setup replaces the uninstaller last.
    if (Result = '') and IsLocked(Dir + 'unins000.exe') then Result := 'unins000.exe';
    if (Result = '') and IsLocked(Dir + 'unins000.dat') then Result := 'unins000.dat';
    for I := 0 to Files.Count - 1 do
      if (Result = '') and FileExists(Dir + Files[I]) then
      begin
        if SetAside.Count = 0 then
        begin
          ForceDirectories(OldVersionDir);
          SaveStringToFile(OldVersionDir + '{#UpdatingMarker}', '', False);
        end;
        if RenameFile(Dir + Files[I], OldVersionDir + Files[I]) then
          SetAside.Add(Files[I])
        else
          Result := Files[I]; // locked since the check
      end;
    if Result = '' then Exit;
    Sleep(500);
  end;
end;

// Moves the old version out of the way before anything is copied, or stops Setup while it is still whole. Setup
// can't undo replacing a file, so a file locked halfway through an update would leave a mix of two versions. This
// way Setup only adds files, and PutOldVersionBack undoes an update that fails.
procedure SetOldVersionAside;
var
  Files: TStringList;
  FindRec: TFindRec;
  InUse: String;
begin
  DelTree(OldVersionDir, True, True, True); // PrepareToInstall has put back what is still needed
  SetAside := TStringList.Create;
  Files := PayloadFiles;
  Files.AddStrings(OldFiles);
  // The one .NET file with a version number in its name. Older versions left one behind with every .NET update.
  if FindFirst(ExpandConstant('{app}\mscordaccore_amd64_amd64_*.dll'), FindRec) then
  begin
    repeat Files.Add(FindRec.Name); until not FindNext(FindRec);
    FindClose(FindRec);
  end;
  repeat
    InUse := MoveToOldVersionDir(Files);
    if InUse = '' then Break;
    Log('Still in use: ' + InUse);
    // Nobody is there to choose Retry in a silent update.
    if WizardSilent() then Abort;
    if SuppressibleMsgBox('Another program is using ' + ExpandConstant('{app}\') + InUse + '.' + #13#10#13#10 +
      'Close that program and choose Retry, or choose Cancel to keep the EzShell you have.',
      mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then Abort;
  until False;
  Files.Free;
end;

// After an update that failed. Setup has removed its new files by now, unless another program is using one: wait
// up to half a minute for that.
procedure PutOldVersionBack;
var
  I, Attempt: Integer;
  Path: String;
begin
  if SetAside = nil then Exit;
  for Attempt := 1 to 60 do
  begin
    for I := SetAside.Count - 1 downto 0 do
    begin
      Path := ExpandConstant('{app}\') + SetAside[I];
      if FileExists(OldVersionDir + SetAside[I]) then DeleteFile(Path); // the new version's
      if RenameFile(OldVersionDir + SetAside[I], Path) then SetAside.Delete(I);
    end;
    if SetAside.Count = 0 then Break;
    Sleep(500);
  end;
  if SetAside.Count = 0 then
  begin
    DeleteFile(OldVersionDir + '{#UpdatingMarker}');
    RemoveDir(OldVersionDir);
  end
  else
    Log('Could not put back: ' + SetAside.CommaText);
end;

// An update that was cut off left parts of the new version, and the whole old one in OldVersionDir: puts that back.
// Returns whether everything is in place.
function UndoCutOffUpdate: Boolean;
var
  FindRec: TFindRec;
  ResultCode: Integer;
begin
  Result := True;
  if not FileExists(OldVersionDir + '{#UpdatingMarker}') then Exit;
  Log('The last update was cut off');
  // Only if it runs: a copy with files missing would show an error and wait.
  if IsLocked(ExpandConstant('{app}\{#MyAppExe}')) then
    Exec(ExpandConstant('{app}\{#MyAppExe}'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  SetAside := TStringList.Create;
  if FindFirst(OldVersionDir + '*', FindRec) then
  begin
    repeat
      if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY = 0) and (FindRec.Name <> '{#UpdatingMarker}') then
        SetAside.Add(FindRec.Name);
    until not FindNext(FindRec);
    FindClose(FindRec);
  end;
  PutOldVersionBack;
  Result := SetAside.Count = 0;
  SetAside := nil;
end;

// Another .NET program can have files with the same names as EzShell's. Installing would replace them, and
// uninstalling would delete them. Returns such a file, or ''.
function FindFileOfOtherProgram(Dir: String): String;
var
  Files: TStringList;
  I: Integer;
begin
  Result := '';
  Dir := AddBackslash(Dir);
  // EzShell's own folder, or a copy of EzShell (perhaps a damaged one) or of its old name.
  if (CompareText(Dir, ExpandConstant('{localappdata}\Programs\{#MyAppName}\')) = 0) or FileExists(Dir + '{#MyAppExe}')
    or FileExists(Dir + 'EzShell.dll') or FileExists(Dir + 'ShellRevive.exe')
    or DirExists(Dir + '{#OldVersionFolder}') then Exit;
  Files := PayloadFiles;
  for I := 0 to Files.Count - 1 do
    if (Result = '') and FileExists(Dir + Files[I]) then Result := Files[I];
  Files.Free;
end;

function OtherProgramMessage(FileName: String): String;
begin
  Result := 'Another program is in this folder, and it also has a file named ' + FileName + '. ' +
    'Installing EzShell here would break that program. Please choose an empty folder.';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Other: String;
begin
  Result := True;
  if (CurPageID <> wpSelectDir) or WizardSilent() then Exit; // PrepareToInstall checks again
  Other := FindFileOfOtherProgram(WizardDirValue);
  if Other = '' then Exit;
  MsgBox(OtherProgramMessage(Other), mbError, MB_OK);
  Result := False;
end;

// Closes a copy that runs from another folder, such as the portable one. The new copy would find it running, show its
// settings and leave. This does what EzShell.exe --exit does, for the first time there is no such file yet.
procedure CloseCopyElsewhere;
var
  ExitEvent: THandle;
  Attempt: Integer;
begin
  for Attempt := 1 to 150 do
  begin
    if not CheckForMutexes('Local\EzShell.SingleInstance') then Exit;
    // Each time: a copy that has only just started may not listen yet. $0002 is EVENT_MODIFY_STATE.
    ExitEvent := OpenEvent($0002, False, 'Local\EzShell.Exit');
    if ExitEvent <> 0 then
    begin
      SetEvent(ExitEvent);
      CloseHandle(ExitEvent);
    end;
    Sleep(200);
  end;
  Log('A copy of EzShell in another folder is still running');
end;

// Ask a running copy to quit before files are replaced. Returning a text stops Setup.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  OldNameExe, Other: String;
begin
  Other := FindFileOfOtherProgram(ExpandConstant('{app}'));
  if Other <> '' then
  begin
    Result := OtherProgramMessage(Other);
    Exit;
  end;
  // Before anything is asked to quit: only a copy that was running is started again if Setup fails or is canceled.
  // The files too: a copy as administrator hides its mutex, and the builds named ShellRevive had another one.
  WasRunning := CheckForMutexes('Local\EzShell.SingleInstance') or IsLocked(ExpandConstant('{app}\{#MyAppExe}'))
    or IsLocked(AddBackslash(OldNameDir) + 'ShellRevive.exe');
  if not UndoCutOffUpdate then
  begin
    Result := 'The last update of EzShell was cut off, and another program is using one of its files. ' +
      'Please restart Windows and try again.';
    Exit;
  end;
  ExistingExe := ExpandConstant('{app}\{#MyAppExe}');
  if FileExists(ExistingExe) then
    Exec(ExistingExe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
  else
  begin
    ExistingExe := '';
    CloseCopyElsewhere;
  end;
  OldFiles := FilesInDepsJson(ExpandConstant('{app}'));
  // Same for a copy installed under the old name.
  OldNameExe := AddBackslash(OldNameDir) + 'ShellRevive.exe';
  if FileExists(OldNameExe) then
  begin
    Exec(OldNameExe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if ExistingExe = '' then ExistingExe := OldNameExe;
  end;
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Files: TStringList;
  I, Attempt: Integer;
begin
  if CurStep = ssInstall then SetOldVersionAside;
  if CurStep = ssPostInstall then
  begin
    Installed := True;
    // If copying a file fails, Setup offers to skip it. The old one is better than none.
    Files := PayloadFiles;
    for I := 0 to Files.Count - 1 do
      if not FileExists(ExpandConstant('{app}\') + Files[I]) then
        RenameFile(OldVersionDir + Files[I], ExpandConstant('{app}\') + Files[I]);
    Files.Free;
    // Marker first. What is still in use after five seconds goes with the next update, or when uninstalling.
    for Attempt := 1 to 10 do
    begin
      if not FileExists(OldVersionDir + '{#UpdatingMarker}') or DeleteFile(OldVersionDir + '{#UpdatingMarker}') then
        DelTree(OldVersionDir, True, True, True);
      if not DirExists(OldVersionDir) then Break;
      Sleep(500);
    end;
    // Leftovers of the builds released as "ShellRevive" (same AppId, old folder and shortcut).
    if CompareText(RemoveBackslashUnlessRoot(ExpandConstant('{app}')), OldNameDir) <> 0 then
      DelTree(OldNameDir, True, True, True);
    DeleteFile(ExpandConstant('{userprograms}\ShellRevive Settings.lnk'));
  end;
end;

// An update that failed or was canceled has closed the running copy: start it again, or the classic menu is gone.
// Not a copy that wasn't running: whoever had closed EzShell doesn't want it back because Setup was canceled.
// (A portable copy that CloseCopyElsewhere closed is not: Setup doesn't know where it is.)
procedure DeinitializeSetup();
var
  ResultCode: Integer;
begin
  if Installed then Exit;
  PutOldVersionBack;
  if WasRunning and (ExistingExe <> '') then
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
    RestoreFailed := not Exec(ExpandConstant('{app}\{#MyAppExe}'), '--restore', '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0);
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
