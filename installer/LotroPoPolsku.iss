; The desktop app's installer (spec 0016). Built by scripts/ci/desktop-release-build-installer.ps1, which the
; pull request leg of .github/workflows/desktop-release.yml and the owner's scripts/sign-desktop-installer.ps1
; run (ADR-0082, amendment of 2026-12-14):
;   ISCC /DAppVersion=X.Y.Z /DPublishDir=<dotnet publish folder> /DRepoRoot=<repo root> /O<out folder> LotroPoPolsku.iss
; With /S<name>=<command> and /DSignToolName=<name> too, it signs the exe, the uninstaller and the
; installer, and /DBuildStamp=X.Y.Z+<12 digits of the commit>.<run id> names the release run the file is
; for (Inno Setup keeps 50 characters of it). Without them it builds an unsigned installer, for a local try.
; The AppId ties every version to the same install: never change it.

#ifndef AppVersion
  #error Pass the version with /DAppVersion=X.Y.Z
#endif
#ifndef PublishDir
  #error Pass the dotnet publish folder with /DPublishDir=<folder>
#endif
#ifndef RepoRoot
  #define RepoRoot AddBackslash(SourcePath) + ".."
#endif

[Setup]
AppId={{53881929-2972-43D8-ACE2-1AED0D822D9F}
AppName=LOTRO po Polsku
AppVersion={#AppVersion}
AppVerName=LOTRO po Polsku {#AppVersion}
AppPublisher=LotroKoniecDev
AppPublisherURL=https://github.com/koniecdev/LotroKoniecDev
VersionInfoVersion={#AppVersion}
#ifdef BuildStamp
; Signed with the file, so the release workflow refuses an installer that was signed for another run.
VersionInfoProductTextVersion={#BuildStamp}
#endif
; For the player alone, in their own profile and with no admin prompt (owner decision 3 of 2026-12-13
; on #1707). Never add PrivilegesRequiredOverridesAllowed: an install for all users would sit in a folder
; the app cannot write to, and every update would need an administrator again.
PrivilegesRequired=lowest
; An update writes its uninstall log anew. The elevated Setup of the move from 0.2.x marks its log as an
; administrator's, so that copy's uninstaller asks for admin rights, and a log that is only added to keeps
; the mark for good. The price: a release that stops shipping a file must delete it in [InstallDelete].
UninstallLogMode=overwrite
; Microsoft supports .NET 10 on client Windows from Windows 10 on, so Setup refuses an older Windows.
MinVersion=10.0
DefaultDirName={autopf}\LotroPoPolsku
; No folder page: {autopf} is the player's own %LOCALAPPDATA%\Programs, and the app keeps its settings,
; log and updates in {app}. Another account can neither read nor change them there, but a folder such as
; C:\Games inherits write rights for every user (ADR-0069, amendment of 2026-12-13).
DisableDirPage=yes
DisableProgramGroupPage=yes
OutputBaseFilename=LotroPoPolsku-Setup-{#AppVersion}
SetupIconFile={#RepoRoot}\src\Player\LotroKoniecDev.DesktopApp.Presentation\Assets\app.ico
UninstallDisplayIcon={app}\LotroPoPolsku.exe
UninstallDisplayName=LOTRO po Polsku
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
; An update closes the running app through the Restart Manager, after the app waited for Setup in its
; start window. The [Run] entry below starts it again, so the Restart Manager does not.
CloseApplications=yes
RestartApplications=no
#ifdef SignToolName
SignTool={#SignToolName}
; The timestamp server, or Certum's cloud key, can refuse for a moment.
SignToolRetryCount=4
SignToolRetryDelay=15000
#endif

[Languages]
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"

[Files]
; The publish folder holds the single-file exe and the native DLLs next to it (datexport.dll, its C
; runtime, Skia, HarfBuzz, ANGLE), so the app unpacks nothing into %TEMP% at its start. \data and
; \updates are the app's own folders at {app}'s root, never shipped, so the uninstaller leaves them alone.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,\data,\updates,\LotroPoPolsku.exe"; Flags: ignoreversion recursesubdirs createallsubdirs
; The one file of ours in that folder. "sign" signs it in the publish folder before it is packed, and
; does nothing without a SignTool. Never put the flag on the line above: datexport.dll and the other
; DLLs are not ours to sign. It comes after every file of the line above, and the restore after a failed
; install relies on that order.
Source: "{#PublishDir}\LotroPoPolsku.exe"; DestDir: "{app}"; Flags: ignoreversion sign; AfterInstall: NoteExeInstalled
Source: "{#RepoRoot}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\LOTRO po Polsku"; Filename: "{app}\LotroPoPolsku.exe"
Name: "{autodesktop}\LOTRO po Polsku"; Filename: "{app}\LotroPoPolsku.exe"

[Run]
; nowait: Setup must not wait for the app to close. No skipifsilent: after a silent update the new version
; starts on its own. postinstall also keeps both entries after the step that removes an old install.
; An elevated Setup (the move from 0.2.x) hands the exe to the player's own Explorer, so the app starts
; without admin rights; runascurrentuser is needed there, because Inno's other choice does nothing for it.
; With no desktop shell a Setup that UAC raised starts nothing, so it never starts the app with that token.
Filename: "{win}\explorer.exe"; Parameters: """{app}\LotroPoPolsku.exe"""; Description: "Uruchom LOTRO po Polsku"; Flags: postinstall nowait runascurrentuser; Check: StartsThroughExplorer
Filename: "{app}\LotroPoPolsku.exe"; Description: "Uruchom LOTRO po Polsku"; Flags: postinstall nowait runascurrentuser; Check: StartsDirectly

; No [UninstallDelete]: uninstall removes only what Setup installed. {app}\data (the settings, the
; log, and from #42 the downloaded translation file and its ledger) and {app}\updates stay. The game
; folder changes only through the app's own question at uninstall (spec 0022). Nothing here may delete
; {app}\updates itself during an install: the running installer of an update sits in it. Only the
; backup below, a folder inside it, and the marker of an unfinished install are deleted.

[Code]
const
  { Held by the running app (RunningCopyClaim in the Presentation project). Every copy holds the
    Global\ name; the plain one matters only when Windows refuses the global one. CheckForMutexes is
    true when any listed name exists. Not an AppMutex directive: that would also stop a silent update,
    which closes the app itself instead. }
  AppRunningMutex = 'LotroPoPolsku_Running,Global\LotroPoPolsku_Running';
  { The app's copy is DesktopReleasePolicy.AfterFailedUpdateArgument. The release smoke test fails when
    the two differ, because the restarted app would then not skip its update. }
  AfterFailedUpdateArgument = '/after-failed-update';
  { The app's copy is EnglishRestoreQuestion.Argument; DesktopAppUninstallArgumentTests keeps the two equal. }
  RestoreEnglishArgument = '/restore-english';
  { The app's copy is AppUpdateWorkspace.FolderName; UnfinishedInstallMarkerNameTests keeps the two equal. }
  UpdatesFolderName = 'updates';
  BackupFolderName = 'install-backup';
  { Written last, so a backup that a full disk cut short is never restored over good files. }
  BackupCompleteName = 'backup-complete.marker';
  { The app's copy is AppUpdateWorkspace.UnfinishedInstallMarkerName; UnfinishedInstallMarkerNameTests keeps the
    two equal. A failed install writes it before its restore and keeps it when not every file came back, so a
    player's start installs that version again (spec 0016, "An install that fails"). Only a success deletes it. }
  UnfinishedInstallName = 'install-unfinished.marker';
  { An antivirus often holds a file it has just seen for a moment, so a copy back is tried for about ten seconds. }
  RestoreTries = 20;
  RestorePause = 500;

  { The installs up to 0.2.x: for all users, under Program Files. }
  OldUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{53881929-2972-43D8-ACE2-1AED0D822D9F}_is1';
  AppExeName = 'LotroPoPolsku.exe';
  ShortcutName = 'LOTRO po Polsku.lnk';

  WtsCurrentSession = $FFFFFFFF;
  WtsUserName = 5;
  MaxUserNameLength = 256;
  DeleteAccess = $00010000;
  GenericWrite = $40000000;
  ShareAll = $00000007;
  OpenExisting = 3;
  InvalidHandle = $FFFFFFFF;
  TokenQuery = $0008;
  TokenElevationTypeClass = 18;
  TokenElevationTypeFull = 2;

var
  ReachedInstall: Boolean;
  FinishedInstall: Boolean;
  BackupMade: Boolean;
  ExeInstalled: Boolean;

function WTSQuerySessionInformation(Server, SessionId: Cardinal; InfoClass: Integer;
  var Buffer: Cardinal; var BytesReturned: Cardinal): Boolean;
  external 'WTSQuerySessionInformationW@wtsapi32.dll stdcall setuponly';

procedure WTSFreeMemory(Memory: Cardinal);
  external 'WTSFreeMemory@wtsapi32.dll stdcall setuponly';

function CopyTextFrom(Dest: String; Source: Cardinal; MaxLength: Integer): Cardinal;
  external 'lstrcpynW@kernel32.dll stdcall setuponly';

function OpenFile(Path: String; Access, Share, Security, Disposition, Flags, Template: Cardinal): Cardinal;
  external 'CreateFileW@kernel32.dll stdcall setuponly';

function CloseOpenFile(Handle: Cardinal): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function GetCurrentProcess(): Cardinal;
  external 'GetCurrentProcess@kernel32.dll stdcall';

function OpenProcessToken(Process, DesiredAccess: Cardinal; var Token: Cardinal): Boolean;
  external 'OpenProcessToken@advapi32.dll stdcall';

function GetTokenInformation(Token: Cardinal; InfoClass: Integer; var Info: Integer; InfoLength: Cardinal;
  var ReturnLength: Cardinal): Boolean;
  external 'GetTokenInformation@advapi32.dll stdcall';

function AppExePath(): String;
begin
  Result := ExpandConstant('{app}\') + AppExeName;
end;

{ Only after the exe's own copy finished: a copy that stopped before the exe, or at it, left the old exe in place. }
procedure NoteExeInstalled();
begin
  ExeInstalled := True;
end;

{ True only for a start that UAC raised: the same rule as the app's own AdminRightsCheck. With UAC off, and for
  the built-in Administrator, every process has admin rights, and the app runs as it is. Never raises. }
function RunsRaisedByUac(): Boolean;
var
  Token, ReturnLength: Cardinal;
  ElevationType: Integer;
begin
  Result := False;
  if not OpenProcessToken(GetCurrentProcess(), TokenQuery, Token) then
    Exit;
  if GetTokenInformation(Token, TokenElevationTypeClass, ElevationType, 4, ReturnLength) then
    Result := ElevationType = TokenElevationTypeFull;
  CloseOpenFile(Token);
end;

{ The [Run] entries ask it after the old app is gone, so it must never raise an error: Setup would end and
  leave the player with no app running. With UAC off it is true too, and Explorer starts the app the same. }
function StartsThroughExplorer(): Boolean;
begin
  Result := IsAdmin() and (FindWindowByClassName('Shell_TrayWnd') <> 0);
end;

function StartsDirectly(): Boolean;
begin
  Result := not StartsThroughExplorer() and not RunsRaisedByUac();
end;

{ The account that sits at the screen. Empty when Windows does not say. }
function DesktopUserName(): String;
var
  Buffer, BytesReturned: Cardinal;
  Name: String;
begin
  Result := '';
  if not WTSQuerySessionInformation(0, WtsCurrentSession, WtsUserName, Buffer, BytesReturned) then
    Exit;
  SetLength(Name, MaxUserNameLength);
  CopyTextFrom(Name, Buffer, MaxUserNameLength);
  WTSFreeMemory(Buffer);
  Result := Copy(Name, 1, Pos(#0, Name) - 1);
end;

{ With the password of another administrator, Setup would install into that administrator's profile, and the
  player would have no app. The log line names neither account: a report of a failed update sends this log, and
  the app can remove only the player's own name from it (#1723). }
function RunsAsAnotherAccount(): Boolean;
var
  DesktopUser: String;
begin
  Result := False;
  if not IsAdmin() then
    Exit;
  DesktopUser := DesktopUserName();
  Result := (DesktopUser <> '') and (AnsiUppercase(DesktopUser) <> AnsiUppercase(GetUserNameString()));
  if Result then
    Log('Setup runs as another account than the one that sits at the screen.');
end;

{ The folder of an install under Program Files that this Setup may replace, or an empty text. Only an
  administrator can remove one, so an ordinary Setup leaves it alone. }
function OldInstallFolder(): String;
begin
  Result := '';
  if not (IsAdmin() and RegQueryStringValue(HKLM32, OldUninstallKey, 'InstallLocation', Result)) then
  begin
    Result := '';
    Exit;
  end;
  Result := RemoveBackslashUnlessRoot(Result);
  if CompareText(Result, RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) = 0 then
    Result := '';
end;

{ Opens the file for a delete and closes it again, which changes nothing. Windows allows it for a running
  exe, and refuses while another program, such as an antivirus, holds the file. }
function CanBeDeleted(const Path: String): Boolean;
var
  Handle: Cardinal;
begin
  Result := not FileExists(Path);
  if Result then
    Exit;
  Handle := OpenFile(Path, DeleteAccess, ShareAll, 0, OpenExisting, 0, 0);
  Result := Handle <> InvalidHandle;
  if Result then
    CloseOpenFile(Handle);
end;

function BackupFolderPath(): String;
begin
  Result := ExpandConstant('{app}\') + UpdatesFolderName + '\' + BackupFolderName;
end;

function UnfinishedInstallPath(): String;
begin
  Result := ExpandConstant('{app}\') + UpdatesFolderName + '\' + UnfinishedInstallName;
end;

{ At the root of the app's folder, its own folders and the uninstaller are not part of the backup: data\ and
  updates\ are never shipped, and the uninstaller is Setup's own. }
function IsLeftOut(const Name: String; AtRoot: Boolean): Boolean;
begin
  Result := AtRoot and ((CompareText(Name, 'data') = 0) or (CompareText(Name, UpdatesFolderName) = 0) or
    (CompareText(Copy(Name, 1, 5), 'unins') = 0));
end;

{ Copies a folder's files into another one, sub-folders included, and stops at the first file it cannot copy. }
function CopyTree(const Source, Dest: String; AtRoot: Boolean): Boolean;
var
  FindRec: TFindRec;
  SourcePath, DestPath: String;
begin
  Result := ForceDirectories(Dest);
  if not Result then
  begin
    Log('Could not make ' + Dest + ' for the backup.');
    Exit;
  end;
  if FindFirst(Source + '\*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') and not IsLeftOut(FindRec.Name, AtRoot) then
        begin
          SourcePath := Source + '\' + FindRec.Name;
          DestPath := Dest + '\' + FindRec.Name;
          if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
            Result := CopyTree(SourcePath, DestPath, False)
          else
          begin
            Result := FileCopy(SourcePath, DestPath, False);
            if not Result then
              Log('Could not copy ' + SourcePath + ' into the backup.');
          end;
          if not Result then
            Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

{ Inno Setup never puts back a file it already replaced when an install fails, so a failed update could
  leave a new exe next to old libraries (spec 0016, #1679). Before every install over an earlier one, silent or
  in the wizard (#1710), every file of the app is copied into a backup. The app still runs here: the Restart
  Manager closes it later, inside the install step, and an error here stops Setup with exit code 7 before any
  file changes. The script stays ASCII, so each Polish letter is written as its code. }
function BackUpBeforeUpdate(): String;
var
  Attempt: Integer;
begin
  Result := '';
  { Whatever the exe: only this run's own backup may ever be restored. With no exe there is nothing to back up,
    so the old backup is deleted once and Setup goes on. }
  if not FileExists(AppExePath()) then
  begin
    DelTree(BackupFolderPath(), True, True, True);
    Exit;
  end;

  { The old backup can stay while another program holds one of its files, so the delete is tried as long as one
    copy back may try. }
  for Attempt := 1 to RestoreTries do
  begin
    DelTree(BackupFolderPath(), True, True, True);
    if not DirExists(BackupFolderPath()) then
      Break;
    if Attempt = 1 then
      Log('The old backup could not be deleted yet, so Setup tries again (try 1 of ' + IntToStr(RestoreTries) + ').');
    if Attempt < RestoreTries then
      Sleep(RestorePause);
  end;

  if DirExists(BackupFolderPath()) or not CopyTree(ExpandConstant('{app}'), BackupFolderPath(), True) or
     not SaveStringToFile(BackupFolderPath() + '\' + BackupCompleteName, 'complete', False) then
  begin
    DelTree(BackupFolderPath(), True, True, True);
    Result := 'Nie mo' + #$017C + 'na zrobi' + #$0107 + ' kopii zapasowej programu przed aktualizacj' + #$0105 +
      ', wi' + #$0119 + 'c nic nie zosta' + #$0142 + 'o zmienione. Uruchom instalator ponownie za chwil' + #$0119 + '.';
    Exit;
  end;
  BackupMade := True;
end;

{ The last moment to stop with nothing changed (exit code 7): an installed 0.2.x that started this Setup
  then runs on and shows its reason. The script stays ASCII, so each Polish letter is written as its code. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  OldFolder: String;
begin
  Result := '';
  if RunsAsAnotherAccount() then
  begin
    Result := 'Zainstaluj program na swoim koncie Windows: uruchom instalator zwyk' + #$0142 + 'ym podw' + #$00F3 +
      'jnym klikni' + #$0119 + 'ciem, bez ' + #$201E + 'Uruchom jako administrator' + #$201D + '.';
    Exit;
  end;

  OldFolder := OldInstallFolder();
  if OldFolder <> '' then
  begin
    { A silent Setup was started by the old app's start window, where no patch can be under way. By hand, the
      old app may be writing the game file, and it is closed by force later. }
    if not WizardSilent() and CheckForMutexes(AppRunningMutex) then
    begin
      Result := 'LOTRO po Polsku jest uruchomione. Zamknij program i uruchom instalator ponownie.';
      Exit;
    end;
    if not CanBeDeleted(OldFolder + '\' + AppExeName) then
    begin
      Result := 'Nie mo' + #$017C + 'na usun' + #$0105#$0107 + ' starej wersji programu, bo blokuje j' + #$0105 +
        ' inny program. Zamknij go i uruchom instalator ponownie.';
      Exit;
    end;
  end;

  Result := BackUpBeforeUpdate();
end;

procedure DeleteWithRetries(const Path: String);
var
  Attempt: Integer;
begin
  for Attempt := 1 to 20 do
  begin
    if not FileExists(Path) or DeleteFile(Path) then
      Exit;
    Sleep(500);
  end;
  Log('Could not delete ' + Path + '.');
end;

{ Only for the move from Program Files, which only an elevated Setup runs: Windows needs that to write the delete
  for its next restart. Only an administrator can change the default folder. An administrator's /DIR= install
  elsewhere may not be so protected, but there the old app, which runs as administrator, was replaceable all
  along (ADR-0069, 2026-11-18 item 3). A refusal is logged, and the move goes on. }
procedure DeleteAtRestart(const Path: String);
begin
  try
    RestartReplace(Path, '');
    Log('Windows will delete ' + Path + ' at its next restart.');
  except
    Log('Could not schedule ' + Path + ' for deletion at the next restart: ' + GetExceptionMessage());
  end;
end;

procedure DeleteOldFile(const Path: String);
begin
  DeleteWithRetries(Path);
  if FileExists(Path) then
    DeleteAtRestart(Path);
end;

procedure AddFile(var Files: TArrayOfString; const Name: String);
begin
  SetArrayLength(Files, GetArrayLength(Files) + 1);
  Files[GetArrayLength(Files) - 1] := Name;
end;

{ Adds the backup's files to Files, as paths below Root. The backup's own marker is not a file of the app. }
procedure CollectFiles(const Root, Relative: String; var Files: TArrayOfString);
var
  FindRec: TFindRec;
begin
  if not FindFirst(Root + '\' + Relative + '*', FindRec) then
    Exit;
  try
    repeat
      if (FindRec.Name <> '.') and (FindRec.Name <> '..') and
         not ((Relative = '') and (CompareText(FindRec.Name, BackupCompleteName) = 0)) then
      begin
        if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
          CollectFiles(Root, Relative + FindRec.Name + '\', Files)
        else
          AddFile(Files, Relative + FindRec.Name);
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

{ A file that is missing, or that cannot be read now, counts as changed, so the restore tries to put it back. }
function SameContent(const BackupPath, AppPath: String): Boolean;
begin
  Result := False;
  if not (FileExists(BackupPath) and FileExists(AppPath)) then
    Exit;
  try
    Result := GetSHA256OfFile(BackupPath) = GetSHA256OfFile(AppPath);
  except
    Log('Could not compare ' + AppPath + ' with its backup: ' + GetExceptionMessage() + '.');
  end;
end;

procedure LogLeft(const Files: TArrayOfString; const Reason: String);
var
  Index: Integer;
begin
  for Index := 0 to GetArrayLength(Files) - 1 do
    if Files[Index] <> '' then
      Log('Left ' + ExpandConstant('{app}\') + Files[Index] + ' as it is: ' + Reason + '.');
end;

{ Copies the files back, every file once per try, and tries again the ones that failed. True when all are back. }
function PutBack(var Files: TArrayOfString): Boolean;
var
  Attempt, Index, Failed: Integer;
  Dest: String;
begin
  for Attempt := 1 to RestoreTries do
  begin
    Failed := 0;
    for Index := 0 to GetArrayLength(Files) - 1 do
      if Files[Index] <> '' then
      begin
        Dest := ExpandConstant('{app}\') + Files[Index];
        if ForceDirectories(ExtractFileDir(Dest)) and FileCopy(BackupFolderPath() + '\' + Files[Index], Dest, False) then
        begin
          if Attempt > 1 then
            Log('Put back ' + Dest + ' on try ' + IntToStr(Attempt) + '.');
          Files[Index] := '';
        end
        else
        begin
          Log('Could not put back ' + Dest + ' (try ' + IntToStr(Attempt) + ' of ' + IntToStr(RestoreTries) + ').');
          Failed := Failed + 1;
        end;
      end;
    Result := Failed = 0;
    if Result then
      Exit;
    if Attempt < RestoreTries then
      Sleep(RestorePause);
  end;
  LogLeft(Files, 'it could not be put back');
end;

{ Opens the file for writing with no sharing and closes it again, which changes nothing. True when it is not
  there, or when no other program has it open now. }
function NobodyHolds(const Path: String): Boolean;
var
  Handle: Cardinal;
begin
  Result := not FileExists(Path);
  if Result then
    Exit;
  Handle := OpenFile(Path, GenericWrite, 0, 0, OpenExisting, 0, 0);
  Result := Handle <> InvalidHandle;
  if Result then
    CloseOpenFile(Handle);
end;

{ Waits, as long as one copy back may try, until no other program holds any of the app's files in the list. }
function WaitUntilFree(const Files: TArrayOfString): Boolean;
var
  Attempt, Index: Integer;
begin
  for Attempt := 1 to RestoreTries do
  begin
    Result := True;
    for Index := 0 to GetArrayLength(Files) - 1 do
      if not NobodyHolds(ExpandConstant('{app}\') + Files[Index]) then
      begin
        Result := False;
        if Attempt = 1 then
          Log('Another program holds ' + ExpandConstant('{app}\') + Files[Index] + ', so the restore waits (try 1 of ' +
            IntToStr(RestoreTries) + ').');
        if Attempt = RestoreTries then
          Log('Another program still holds ' + ExpandConstant('{app}\') + Files[Index] + '.');
      end;
    if Result then
      Exit;
    if Attempt < RestoreTries then
      Sleep(RestorePause);
  end;
end;

{ Puts back the files the failed install changed, and is true when all are back (spec 0016, "An install that
  fails"). Once the copy installed the new exe, every library is new too ([Files] order), so the restore is all
  or nothing then: it waits for every changed file and puts the exe back first. An exe the copy never replaced is
  still the old one, so the restore puts back what it can toward the old version, with no wait. }
function RestoreBackup(): Boolean;
var
  Files, Changed, Exe, Targets: TArrayOfString;
  Index: Integer;
  ExeChanged: Boolean;
begin
  CollectFiles(BackupFolderPath(), '', Files);
  for Index := 0 to GetArrayLength(Files) - 1 do
    if (CompareText(Files[Index], AppExeName) <> 0) and
       not SameContent(BackupFolderPath() + '\' + Files[Index], ExpandConstant('{app}\') + Files[Index]) then
      AddFile(Changed, Files[Index]);
  { Decided from the files themselves, not from the backup's list: a backup that lost its exe counts as changed. }
  ExeChanged := ExeInstalled and not SameContent(BackupFolderPath() + '\' + AppExeName, AppExePath());
  if not ExeInstalled and not FileExists(AppExePath()) then
    AddFile(Changed, AppExeName);

  if ExeChanged then
  begin
    Exe := [AppExeName];
    for Index := 0 to GetArrayLength(Changed) - 1 do
      AddFile(Targets, Changed[Index]);
    AddFile(Targets, AppExeName);
    if not WaitUntilFree(Targets) then
    begin
      LogLeft(Targets, 'another program held a changed file, so the restore copied nothing and the new exe stays with the new libraries');
      Result := False;
      Exit;
    end;
    if not PutBack(Exe) then
    begin
      LogLeft(Changed, 'the exe could not go back first');
      Result := False;
      Exit;
    end;
  end;
  Result := PutBack(Changed);
end;

{ Logged and left to the second try after the backup is gone, which frees its space on a full disk. }
function WriteUnfinishedInstallMarker(): Boolean;
begin
  Result := SaveStringToFile(UnfinishedInstallPath(), 'unfinished', False);
  if not Result then
    Log('Could not write ' + UnfinishedInstallPath() + '.');
end;

{ Removes an install under Program Files after the new one is complete. Not with the old uninstaller: it
  refuses while the app runs, and it starts a copy of itself from the player's %TEMP% with admin rights. The
  list holds the files every version up to 0.2.2 installed, so nothing else in that folder is touched. data\
  stays: the new app copies the settings and the ledgers from it, without admin rights. }
procedure RemoveOldInstall(const OldFolder: String);
var
  Attempt, Index, ResultCode: Integer;
  Files: TArrayOfString;
begin
  Log('Removing the old install in ' + OldFolder + '.');
  { Only this account's copy: another account's new app may be writing its game file now, and Setup cannot see
    its mutex. Never /T: this Setup can be a child of the app it ends. }
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /FI "IMAGENAME eq ' + AppExeName + '" /FI "USERNAME eq ' +
    GetUserNameString() + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  for Attempt := 1 to 30 do
  begin
    if not CheckForMutexes(AppRunningMutex) then
      Break;
    Sleep(500);
  end;

  { An old exe that stays would start and run the installer again at each of its starts, so it loses at least its
    name, and when another program holds it even against that, Windows deletes it at its next restart (#1712). }
  DeleteWithRetries(OldFolder + '\' + AppExeName);
  if FileExists(OldFolder + '\' + AppExeName) and
     not RenameFile(OldFolder + '\' + AppExeName, OldFolder + '\' + AppExeName + '.old') then
  begin
    Log('Could not rename the old exe either.');
    DeleteAtRestart(OldFolder + '\' + AppExeName);
  end;

  Files := ['LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.md', 'av_libglesv2.dll', 'datexport.dll',
    'libHarfBuzzSharp.dll', 'libSkiaSharp.dll', 'msvcp71.dll', 'msvcp90.dll', 'msvcr71.dll', 'msvcr80.dll',
    'zlib1T.dll', 'unins000.exe', 'unins000.dat', 'unins000.msg'];
  for Index := 0 to GetArrayLength(Files) - 1 do
    DeleteOldFile(OldFolder + '\' + Files[Index]);

  DeleteFile(ExpandConstant('{commondesktop}\') + ShortcutName);
  DeleteFile(ExpandConstant('{commonprograms}\') + ShortcutName);
  if not RegDeleteKeyIncludingSubkeys(HKLM32, OldUninstallKey) then
    Log('Could not delete the old uninstall entry.');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  OldFolder: String;
begin
  if CurStep = ssInstall then
    ReachedInstall := True;
  if CurStep = ssPostInstall then
  begin
    FinishedInstall := True;
    { Before the [Run] entries start the new version, which would otherwise install itself again. }
    DeleteWithRetries(UnfinishedInstallPath());
    DelTree(BackupFolderPath(), True, True, True);
    OldFolder := OldInstallFolder();
    if OldFolder <> '' then
      RemoveOldInstall(OldFolder);
  end;
end;

{ After an install over an earlier one that failed during the copy, silent or in the wizard: the changed files
  go back from the backup (#1710). The marker is written first, so a crash during the restore keeps it too, and
  it stays when not every file came back or when an earlier failed install left it. After a silent install the
  app then starts again with the flag, so that one start skips the update and opens the main window with the
  reason (owner decisions of 2026-11-16 on #45 and 2026-12-08 on #1679). No restart while the app still runs,
  and none without its exe. A crash or a power cut during the copy runs none of this. }
procedure DeinitializeSetup();
var
  ResultCode: Integer;
  HadMarker, Restored: Boolean;
begin
  if not (ReachedInstall and not FinishedInstall) then
    Exit;

  if BackupMade then
  begin
    HadMarker := FileExists(UnfinishedInstallPath());
    WriteUnfinishedInstallMarker();
    Restored := FileExists(BackupFolderPath() + '\' + BackupCompleteName) and RestoreBackup();
    if Restored and not HadMarker then
      DeleteWithRetries(UnfinishedInstallPath());
    DelTree(BackupFolderPath(), True, True, True);
    if not Restored and not FileExists(UnfinishedInstallPath()) then
      WriteUnfinishedInstallMarker();
  end;

  { Never from a Setup that UAC raised: the app would only show its message, with that token. }
  if WizardSilent() and not RunsRaisedByUac() and not CheckForMutexes(AppRunningMutex) and FileExists(AppExePath()) then
    Exec(AppExePath(), AfterFailedUpdateArgument, ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ResultCode);
end;

{ After Inno's own "remove?" confirmation and before any file goes, the app asks whether to give the game back
  its English (spec 0022). Never from a silent uninstall, and never from one that UAC raised: the app would run
  with that token, and any program of the player can change the game folder it reads (owner decision of
  2026-12-15). The uninstall goes on whatever the app does. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep <> usUninstall then
    Exit;
  if UninstallSilent() or RunsRaisedByUac() or not FileExists(AppExePath()) then
    Exit;
  if Exec(AppExePath(), RestoreEnglishArgument, ExpandConstant('{app}'), SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode) then
    Log('The question about the game''s English ended with ' + IntToStr(ResultCode) + '.')
  else
    Log('The question about the game''s English did not start: ' + SysErrorMessage(ResultCode));
end;

{ The uninstaller cannot remove a running exe, so it asks the player to close the app first. A silent
  uninstall cannot ask, so it stops and removes nothing. The script stays ASCII, so the one Polish
  letter is written as its code (#$0107 is the letter c with an acute accent). }
function InitializeUninstall(): Boolean;
begin
  Result := True;
  while CheckForMutexes(AppRunningMutex) do
  begin
    if UninstallSilent() or
       (MsgBox('LOTRO po Polsku jest uruchomione. Zamknij program i kliknij OK, aby go odinstalowa' + #$0107 +
               ', albo kliknij Anuluj.', mbError, MB_OKCANCEL) <> IDOK) then
    begin
      Result := False;
      Exit;
    end;
  end;
end;
