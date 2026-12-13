; The desktop app's installer (spec 0016). Built by .github/workflows/desktop-release.yml:
;   ISCC /DAppVersion=X.Y.Z /DPublishDir=<dotnet publish folder> /DRepoRoot=<repo root> /O<out folder> LotroPoPolsku.iss
; With /S<name>=<command> and /DSignToolName=<name> too, it signs the exe, the uninstaller and the
; installer (ADR-0082). Without them it builds an unsigned installer, for a local try.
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
; All users, in Program Files (x86): the app is x86, so Setup runs in 32-bit mode.
PrivilegesRequired=admin
; Microsoft supports .NET 10 on client Windows from Windows 10 on, so Setup refuses an older Windows.
MinVersion=10.0
DefaultDirName={autopf}\LotroPoPolsku
; No folder page: the app runs as administrator and keeps its settings, log and updates in {app}
; (ADR-0069 amendment of 2026-11-18). That is safe only under Program Files, which only
; administrators can change; a folder such as C:\Games inherits write rights for every user. /DIR=
; and an earlier install's folder can still move it, and both need an administrator. Never add
; PrivilegesRequiredOverridesAllowed: a per-user install puts {autopf} in the player's own profile.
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
; The timestamp server, or Certum's key right after the login, can refuse for a moment.
SignToolRetryCount=4
SignToolRetryDelay=15000
#endif

[Languages]
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"

[Files]
; The publish folder holds the single-file exe and the native DLLs next to it (datexport.dll, its C
; runtime, Skia, HarfBuzz, ANGLE): the app runs as administrator, so it never unpacks them into the
; player's %TEMP%. \data and \updates are the app's own folders at {app}'s root, never shipped, so
; the uninstaller leaves them alone.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,\data,\updates,\LotroPoPolsku.exe"; Flags: ignoreversion recursesubdirs createallsubdirs
; The one file of ours in that folder. "sign" signs it in the publish folder before it is packed, and
; does nothing without a SignTool. Never put the flag on the line above: datexport.dll and the other
; DLLs are not ours to sign.
Source: "{#PublishDir}\LotroPoPolsku.exe"; DestDir: "{app}"; Flags: ignoreversion sign
Source: "{#RepoRoot}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\LOTRO po Polsku"; Filename: "{app}\LotroPoPolsku.exe"
Name: "{autodesktop}\LOTRO po Polsku"; Filename: "{app}\LotroPoPolsku.exe"

[Run]
; runascurrentuser: started by the elevated Setup, so no second prompt and no error 740, because the
; app asks for admin rights (#1464). nowait: Setup must not wait for the app to close. No
; skipifsilent: after a silent update the new version starts on its own.
Filename: "{app}\LotroPoPolsku.exe"; Description: "Uruchom LOTRO po Polsku"; Flags: postinstall nowait runascurrentuser

; No [UninstallDelete]: uninstall removes only what Setup installed. {app}\data (the settings, the
; log, and from #42 the downloaded translation file and its ledger) and {app}\updates stay, and the
; game folder is never touched. Nothing here may delete {app}\updates itself during an install: the
; running installer of an update sits in it. Only the backup below, a folder inside it, is deleted.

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
  BackupFolderName = 'install-backup';
  { Written last, so a backup that a full disk cut short is never restored over good files. }
  BackupCompleteName = 'backup-complete.marker';

var
  ReachedInstall: Boolean;
  FinishedInstall: Boolean;

function AppExePath(): String;
begin
  Result := ExpandConstant('{app}\LotroPoPolsku.exe');
end;

function BackupFolderPath(): String;
begin
  Result := ExpandConstant('{app}\updates\') + BackupFolderName;
end;

{ At the root of the app's folder, its own folders and the uninstaller are not part of the backup: data\ and
  updates\ are never shipped, and the uninstaller is Setup's own. }
function IsLeftOut(const Name: String; AtRoot: Boolean): Boolean;
begin
  Result := AtRoot and ((CompareText(Name, 'data') = 0) or (CompareText(Name, 'updates') = 0) or
    (CompareText(Copy(Name, 1, 5), 'unins') = 0));
end;

{ Copies a folder's files into another one, sub-folders included. Stops at the first file it cannot
  copy when StopOnError is set, and goes on otherwise. }
function CopyTree(const Source, Dest: String; AtRoot, StopOnError: Boolean): Boolean;
var
  FindRec: TFindRec;
  SourcePath, DestPath: String;
begin
  Result := True;
  if not ForceDirectories(Dest) then
  begin
    Result := False;
    Exit;
  end;
  if FindFirst(Source + '\*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') and not IsLeftOut(FindRec.Name, AtRoot) and
           not (AtRoot and (CompareText(FindRec.Name, BackupCompleteName) = 0)) then
        begin
          SourcePath := Source + '\' + FindRec.Name;
          DestPath := Dest + '\' + FindRec.Name;
          if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
          begin
            if not CopyTree(SourcePath, DestPath, False, StopOnError) then
              Result := False;
          end
          else if not FileCopy(SourcePath, DestPath, False) then
            Result := False;
          if StopOnError and not Result then
            Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

{ Inno Setup never puts back a file it already replaced when an install fails, so a failed update could
  leave a new exe next to old libraries (spec 0016, #1679). Before a silent update, every file of the
  app is copied into a backup. The app still runs here: the Restart Manager closes it later, inside the
  install step, and an error here stops Setup with exit code 7 before any file changes. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not (WizardSilent() and FileExists(AppExePath())) then
    Exit;

  DelTree(BackupFolderPath(), True, True, True);
  if not CopyTree(ExpandConstant('{app}'), BackupFolderPath(), True, True) or
     not SaveStringToFile(BackupFolderPath() + '\' + BackupCompleteName, 'complete', False) then
  begin
    DelTree(BackupFolderPath(), True, True, True);
    Result := 'The app could not be backed up before the update, so nothing was changed.';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    ReachedInstall := True;
  if CurStep = ssPostInstall then
  begin
    FinishedInstall := True;
    DelTree(BackupFolderPath(), True, True, True);
  end;
end;

{ After a silent install that failed during the copy: the backup goes back, file by file, and the old
  version starts again with the flag, so that one start skips the update and opens the main window
  with the reason (owner decisions of 2026-11-16 on #45 and 2026-12-08 on #1679). No restart while the
  app still runs, and none without its exe. A crash or a power cut during the copy runs none of this. }
procedure DeinitializeSetup();
var
  ResultCode: Integer;
begin
  if not (WizardSilent() and ReachedInstall and not FinishedInstall) then
    Exit;

  if FileExists(BackupFolderPath() + '\' + BackupCompleteName) then
  begin
    CopyTree(BackupFolderPath(), ExpandConstant('{app}'), True, False);
    DelTree(BackupFolderPath(), True, True, True);
  end;

  if not CheckForMutexes(AppRunningMutex) and FileExists(AppExePath()) then
    Exec(AppExePath(), AfterFailedUpdateArgument, ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ResultCode);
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
