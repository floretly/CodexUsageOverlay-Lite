#define MyAppName "QuotaBar"
#define MyAppExeName "QuotaBar.exe"
#define MyLauncherExeName "QuotaBarLauncher.exe"
#define MyAppVersion GetStringFileInfo("bin\QuotaBar.exe", "ProductVersion")
#define MyRepo "https://github.com/floretly/QuotaBar"

[Setup]
AppId={{B31A1F17-9A5D-4F46-8E32-2BBD4F9E7F01}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=Floretly
AppPublisherURL={#MyRepo}
AppSupportURL={#MyRepo}/issues
AppUpdatesURL={#MyRepo}/releases/latest
DefaultDirName={code:DefaultInstallDir}
UsePreviousAppDir=no
DefaultGroupName={#MyAppName}
UsePreviousGroup=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=dist
OutputBaseFilename={#MyAppName}-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=installer-assets\app-icon.ico
LicenseFile=LICENSE
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\{#MyAppExeName}

[Files]
Source: "bin\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "bin\{#MyLauncherExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\QuotaBar 控制面板"; Filename: "{app}\{#MyLauncherExeName}"; WorkingDir: "{app}"
Name: "{group}\QuotaBar"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\QuotaBar 设置"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--settings"
Name: "{group}\开源许可证"; Filename: "{app}\LICENSE"
Name: "{group}\第三方来源说明"; Filename: "{app}\THIRD_PARTY_NOTICES.md"
Name: "{userdesktop}\QuotaBar"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{userdesktop}\QuotaBar 控制面板"; Filename: "{app}\{#MyLauncherExeName}"; WorkingDir: "{app}"
Name: "{userstartup}\QuotaBar"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 QuotaBar"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#MyLauncherExeName}"; Parameters: "--stop"; Flags: runhidden skipifdoesntexist; RunOnceId: "StopCodexUsageOverlay"

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{B31A1F17-9A5D-4F46-8E32-2BBD4F9E7F01}_is1';
var
  PreviousDir, PreviousName, PreviousUninstaller, OldDefault, NewDefault: String;
  WasRunning: Boolean;

function SameDir(A, B: String): Boolean;
begin
  Result := (A <> '') and (B <> '') and
    (CompareText(RemoveBackslashUnlessRoot(A), RemoveBackslashUnlessRoot(B)) = 0);
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  OldDefault := ExpandConstant('{localappdata}\Programs\Codex Usage Overlay Lite');
  NewDefault := ExpandConstant('{localappdata}\Programs\QuotaBar');
  { Read the original registration before Setup replaces it, including v1.0.19. }
  if not RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', PreviousDir) then
    RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: App Path', PreviousDir);
  PreviousDir := RemoveBackslashUnlessRoot(PreviousDir);
  RegQueryStringValue(HKCU, UninstallKey, 'DisplayName', PreviousName);
  RegQueryStringValue(HKCU, UninstallKey, 'UninstallString', PreviousUninstaller);
  WasRunning := CheckForMutexes('Local\CodexUsageOverlay-7E2EBB20');
end;

function DefaultInstallDir(Param: String): String;
begin
  if (PreviousDir = '') or SameDir(PreviousDir, OldDefault) then
    Result := NewDefault
  else
    Result := PreviousDir;
end;

function MovingDefault: Boolean;
begin
  Result := SameDir(PreviousDir, OldDefault) and SameDir(ExpandConstant('{app}'), NewDefault);
end;

function GetDirectoryAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function DirectoryHasFiles(Dir: String): Boolean;
var
  Item: TFindRec;
begin
  Result := False;
  if FindFirst(Dir + '\*', Item) then
  try
    repeat
      if (Item.Name <> '.') and (Item.Name <> '..') then
      begin
        Result := True;
        Exit;
      end;
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not MovingDefault then Exit;
  if (DirExists(PreviousDir) and ((GetDirectoryAttributes(PreviousDir) and $400) <> 0)) or
     (DirExists(NewDefault) and ((GetDirectoryAttributes(NewDefault) and $400) <> 0)) then
    Result := '安装目录是链接，无法安全迁移。请先检查目录。'
  else if DirExists(NewDefault) and DirectoryHasFiles(NewDefault) then
    Result := 'QuotaBar 目标目录已有文件。请先备份并移走其中的文件，再重试安装。';
end;

procedure RegisterExtraCloseApplicationsResources;
begin
  { Windows Restart Manager only tracks the files of this registered installation. }
  if MovingDefault or SameDir(PreviousDir, ExpandConstant('{app}')) then
  begin
    RegisterExtraCloseApplicationsResource(False, PreviousDir + '\CodexUsageOverlay.exe');
    RegisterExtraCloseApplicationsResource(False, PreviousDir + '\CodexUsageOverlayLauncher.exe');
    if MovingDefault then
    begin
      RegisterExtraCloseApplicationsResource(False, PreviousDir + '\QuotaBar.exe');
      RegisterExtraCloseApplicationsResource(False, PreviousDir + '\QuotaBarLauncher.exe');
    end;
  end;
end;

procedure RetireFile(Name: String);
begin
  if FileExists(Name) and not DeleteFile(Name) then
    Log('Could not retire old file: ' + Name);
end;

procedure PreserveFile(Name: String);
var
  Src, Dest: String;
begin
  Src := PreviousDir + '\' + Name;
  Dest := NewDefault + '\' + Name;
  if FileExists(Src) and not FileExists(Dest) and not RenameFile(Src, Dest) then
    Log('Retained old file: ' + Src);
end;

procedure RetireLegacyLinks;
var
  GroupDir: String;
begin
  GroupDir := ExpandConstant('{userprograms}\Codex Usage Overlay Lite');
  RetireFile(ExpandConstant('{userdesktop}\Codex 用量显示.lnk'));
  RetireFile(ExpandConstant('{userdesktop}\Codex Overlay 控制面板.lnk'));
  RetireFile(ExpandConstant('{userstartup}\Codex Usage Overlay Lite.lnk'));
  RetireFile(GroupDir + '\Codex Overlay 控制面板.lnk');
  RetireFile(GroupDir + '\Codex 用量显示.lnk');
  RetireFile(GroupDir + '\显示设置.lnk');
  RetireFile(GroupDir + '\开源许可证.lnk');
  RetireFile(GroupDir + '\第三方来源说明.lnk');
  RemoveDir(GroupDir);
end;

procedure FinishMigration;
var
  RegisteredDir: String;
  Item: TFindRec;
begin
  { Never remove an existing installation before the replacement is registered. }
  if not (MovingDefault or SameDir(PreviousDir, ExpandConstant('{app}'))) then Exit;
  if not RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', RegisteredDir) or
     not SameDir(RegisteredDir, ExpandConstant('{app}')) or
     not FileExists(ExpandConstant('{app}\QuotaBar.exe')) or
     not FileExists(ExpandConstant('{app}\QuotaBarLauncher.exe')) or
     not FileExists(ExpandConstant('{userstartup}\QuotaBar.lnk')) then Exit;

  if Pos('Codex Usage Overlay Lite', PreviousName) = 1 then
  begin
    RetireLegacyLinks;
    RetireFile(PreviousDir + '\CodexUsageOverlay.exe');
    RetireFile(PreviousDir + '\CodexUsageOverlayLauncher.exe');
  end;
  if not MovingDefault then Exit;

  { Very old builds stored settings beside the exe. AppDataPaths imports only missing fields. }
  PreserveFile('settings.ini');
  PreserveFile('usage-cache.ini');
  PreserveFile('reset-radar-cache.json');
  PreserveFile('reset-radar-state.ini');
  if FindFirst(PreviousDir + '\*.bak', Item) then
  try
    repeat
      if (Item.Attributes and (FILE_ATTRIBUTE_DIRECTORY or $400)) = 0 then
        PreserveFile(Item.Name);
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;

  RetireFile(PreviousDir + '\QuotaBar.exe');
  RetireFile(PreviousDir + '\QuotaBarLauncher.exe');
  RetireFile(PreviousDir + '\LICENSE');
  RetireFile(PreviousDir + '\THIRD_PARTY_NOTICES.md');
  if CompareText(RemoveQuotes(PreviousUninstaller), PreviousDir + '\unins000.exe') = 0 then
  begin
    RetireFile(PreviousDir + '\unins000.exe');
    RetireFile(PreviousDir + '\unins000.dat');
    RetireFile(PreviousDir + '\unins000.msg');
  end;
  { Non-recursive: leave unrelated files and user-created folders untouched. }
  if DirExists(PreviousDir) and not RemoveDir(PreviousDir) then
    Log('Some files were retained in ' + PreviousDir);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  StartParam: String;
begin
  if CurStep <> ssPostInstall then Exit;
  FinishMigration;
  StartParam := ExpandConstant('{param:STARTQUOTABAR|auto}');
  if WizardSilent and ((StartParam = '1') or
      ((StartParam = 'auto') and WasRunning and (PreviousDir <> ''))) then
    if not ExecAsOriginalUser(ExpandConstant('{app}\QuotaBar.exe'), '', ExpandConstant('{app}'),
        SW_SHOWNORMAL, ewNoWait, Code) then
      Log('Failed to start QuotaBar: ' + SysErrorMessage(Code));
end;
