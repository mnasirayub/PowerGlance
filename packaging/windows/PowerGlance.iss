; Windows installer. Built by build.ps1, which passes AppVersion.
#ifndef AppVersion
  #error Run build.ps1 instead of compiling this file directly
#endif

[Setup]
AppId={{7D1B0E5C-2C0B-4C5E-9A53-6B0B7E0F4A11}
AppName=PowerGlance
AppVersion={#AppVersion}
AppPublisher=Muhammad Nasir Ayub
AppPublisherURL=https://github.com/mnasirayub/PowerGlance
AppSupportURL=https://github.com/mnasirayub/PowerGlance/issues
VersionInfoVersion={#AppVersion}
; Installs for the current user, so no administrator rights are needed.
PrivilegesRequired=lowest
DefaultDirName={autopf}\PowerGlance
DisableProgramGroupPage=yes
DisableDirPage=auto
LicenseFile=..\..\LICENSE
SetupIconFile=..\..\assets\powerglance.ico
UninstallDisplayIcon={app}\PowerGlance.exe
WizardStyle=modern
MinVersion=10.0
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2
SolidCompression=yes
OutputDir=..\..\dist
OutputBaseFilename=PowerGlance-Setup-{#AppVersion}

[Tasks]
Name: startup; Description: "Start PowerGlance with Windows"
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "..\..\dist\PowerGlance.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\PowerGlance"; Filename: "{app}\PowerGlance.exe"
Name: "{autodesktop}\PowerGlance"; Filename: "{app}\PowerGlance.exe"; Tasks: desktopicon

[Registry]
; The same value that "Start with Windows" in the app's menu switches on and off.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PowerGlance"; ValueData: """{app}\PowerGlance.exe"" -Quiet"; Tasks: startup

[Run]
Filename: "{app}\PowerGlance.exe"; Description: "{cm:LaunchProgram,PowerGlance}"; Flags: nowait postinstall skipifsilent

[Code]
const RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function CloseApp: Boolean;
var Code: Integer;
begin
  if FileExists(ExpandConstant('{app}\PowerGlance.exe')) then
    Exec(ExpandConstant('{app}\PowerGlance.exe'), '-Exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := not CheckForMutexes('Local\PowerGlance');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not CloseApp then
    Result := 'PowerGlance is still running. Right-click its tray icon, choose Exit, and try again.';
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseApp;
  if not Result then
    SuppressibleMsgBox('PowerGlance is still running. Right-click its tray icon, choose Exit, and try again.', mbError, MB_OK, IDOK);
end;

{ The app may have switched its start entry on after setup, so remove it here, but only if it is ours. }
procedure CurUninstallStepChanged(Step: TUninstallStep);
var Command: String;
begin
  if (Step = usUninstall) and RegQueryStringValue(HKCU, RunKey, 'PowerGlance', Command)
     and (Pos(Lowercase(ExpandConstant('{app}\PowerGlance.exe')), Lowercase(Command)) > 0) then
    RegDeleteValue(HKCU, RunKey, 'PowerGlance');
end;
