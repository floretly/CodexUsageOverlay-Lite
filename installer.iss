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
DefaultDirName={localappdata}\Programs\{#MyAppName}
UsePreviousAppDir=yes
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

[InstallDelete]
; Only remove the old product's files on an in-place upgrade.
Type: files; Name: "{app}\CodexUsageOverlay.exe"; Check: LegacyInstall
Type: files; Name: "{app}\CodexUsageOverlayLauncher.exe"; Check: LegacyInstall
Type: files; Name: "{userdesktop}\Codex 用量显示.lnk"; Check: LegacyInstall
Type: files; Name: "{userdesktop}\Codex Overlay 控制面板.lnk"; Check: LegacyInstall
Type: files; Name: "{userstartup}\Codex Usage Overlay Lite.lnk"; Check: LegacyInstall
Type: files; Name: "{userprograms}\Codex Usage Overlay Lite\Codex Overlay 控制面板.lnk"; Check: LegacyInstall
Type: files; Name: "{userprograms}\Codex Usage Overlay Lite\Codex 用量显示.lnk"; Check: LegacyInstall
Type: files; Name: "{userprograms}\Codex Usage Overlay Lite\显示设置.lnk"; Check: LegacyInstall
Type: files; Name: "{userprograms}\Codex Usage Overlay Lite\开源许可证.lnk"; Check: LegacyInstall
Type: files; Name: "{userprograms}\Codex Usage Overlay Lite\第三方来源说明.lnk"; Check: LegacyInstall
Type: dirifempty; Name: "{userprograms}\Codex Usage Overlay Lite"; Check: LegacyInstall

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
Filename: "{app}\{#MyAppExeName}"; Flags: nowait skipifnotsilent; Check: StartAfterUpdate

[UninstallRun]
Filename: "{app}\{#MyLauncherExeName}"; Parameters: "--stop"; Flags: runhidden skipifdoesntexist; RunOnceId: "StopCodexUsageOverlay"

[Code]
function LegacyInstall: Boolean;
var
  PreviousDir, PreviousName: String;
begin
  Result := RegQueryStringValue(HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{B31A1F17-9A5D-4F46-8E32-2BBD4F9E7F01}_is1',
    'InstallLocation', PreviousDir) and
    RegQueryStringValue(HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{B31A1F17-9A5D-4F46-8E32-2BBD4F9E7F01}_is1',
    'DisplayName', PreviousName) and (Pos('Codex Usage Overlay Lite', PreviousName) = 1) and
    (CompareText(AddBackslash(PreviousDir), AddBackslash(ExpandConstant('{app}'))) = 0);
end;

function StartAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:STARTQUOTABAR|0}') = '1';
end;
