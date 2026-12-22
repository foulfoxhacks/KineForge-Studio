; KineForge installer (Inno Setup 6). Built by scripts\build-installer.ps1, which passes
; /DAppVersion, /DStageDir and /DOutDir. SPDX-License-Identifier: Apache-2.0
;
; Per-user install, no administrator rights. User data lives in %LOCALAPPDATA%\KineForge and is
; never removed by this installer or its uninstaller.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef StageDir
  #define StageDir "..\out\stage"
#endif
#ifndef OutDir
  #define OutDir "..\dist"
#endif
; /DTestBuild makes an installer that can be installed next to a real KineForge for validation:
; its own AppId, shortcuts, uninstall entry and Run value, so testing never touches the user's install.
#ifdef TestBuild
  #define AppIdGuid "{{B0E3C9A4-6A2F-4C55-9C1E-7D0F3E5A2B11}"
  #define ProductName "KineForge Test"
  #define OutputName "KineForge-Setup-x64-test"
#else
  #define AppIdGuid "{{6E0C3F2B-8D4A-4F6E-9B1A-3C7D5E2F9A10}"
  #define ProductName "KineForge"
  #define OutputName "KineForge-Setup-x64"
#endif

[Setup]
AppId={#AppIdGuid}
AppName={#ProductName}
AppVersion={#AppVersion}
AppVerName={#ProductName} {#AppVersion}
AppPublisher=KineForge contributors
AppPublisherURL=https://github.com/foulfoxhacks/KineForge-Studio
AppSupportURL=https://github.com/foulfoxhacks/KineForge-Studio/issues
AppComments=Build your movement. Connect your world.
DefaultDirName={localappdata}\Programs\{#ProductName}
DefaultGroupName={#ProductName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutDir}
OutputBaseFilename={#OutputName}
SetupIconFile=..\assets\kineforge.ico
UninstallDisplayIcon={app}\KineForge.exe
UninstallDisplayName={#ProductName} {#AppVersion}
WizardStyle=modern
WizardImageFile=..\assets\brand\wizard-large.bmp
WizardSmallImageFile=..\assets\brand\wizard-small.bmp
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoProductName=KineForge
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "steamvrdriver"; Description: "Register the KineForge SteamVR driver (virtual trackers in SteamVR games; not needed for VRChat OSC)"; GroupDescription: "SteamVR:"; Flags: unchecked; Check: SteamVrInstalled

[InstallDelete]
; Files of older versions that are no longer shipped. Only program files, never user data.
Type: filesandordirs; Name: "{app}\vision\_internal"

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "portable.flag"

[Icons]
Name: "{group}\{#ProductName}"; Filename: "{app}\KineForge.exe"
Name: "{group}\{#ProductName} documentation"; Filename: "{app}\docs\index.md"
Name: "{group}\Uninstall {#ProductName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#ProductName}"; Filename: "{app}\KineForge.exe"; Tasks: desktopicon

[Registry]
; Studio's "Start with Windows" writes this value; remove it when KineForge is uninstalled.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "{#ProductName}"; ValueType: none; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\KineForge.exe"; Parameters: "--register-driver"; StatusMsg: "Registering the SteamVR driver..."; Flags: runhidden waituntilterminated; Tasks: steamvrdriver
Filename: "{app}\KineForge.exe"; Description: "Start KineForge"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Removes only driver registrations that point into this installation.
Filename: "{app}\KineForge.exe"; Parameters: "--unregister-driver"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterDriver"

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Code]
function SteamVrInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\openvr\openvrpaths.vrpath'));
end;

function IsProcessRunning(Name: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\cmd.exe'), '/C tasklist /FI "IMAGENAME eq ' + Name + '" | find /I "' + Name + '" >nul', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if IsProcessRunning('KineForge.Engine.exe') or IsProcessRunning('KineForge.Spatial.exe') or IsProcessRunning('KineForge.Browser.exe') then
    if SuppressibleMsgBox('KineForge (the tracking engine or Spatial) is running. Close KineForge before continuing.' + #13#10 + 'Continue anyway?', mbConfirmation, MB_YESNO, IDYES) = IDNO then
      Result := False;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpSelectTasks) and not SteamVrInstalled then
    WizardForm.TasksList.Hint := 'SteamVR was not found. KineForge still works with VRChat OSC.';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    if DirExists(ExpandConstant('{localappdata}\KineForge')) then
      SuppressibleMsgBox('Your profiles, calibration, settings and recordings were kept in ' + ExpandConstant('{localappdata}\KineForge') + '.' + #13#10 +
                         'Delete that folder yourself if you no longer need them.', mbInformation, MB_OK, IDOK);
end;
