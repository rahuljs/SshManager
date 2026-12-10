; SSH Manager — per-user installer (no admin rights needed).
; Build:  iscc /DMyVersion=1.2.3 /DSourceDir=..\artifacts\publish installer\SshManager.iss
; CI passes both defines; the defaults below are for local experiments.

#ifndef MyVersion
  #define MyVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define MyAppName "SSH Manager"
#define MyAppExe "SshManager.exe"
#define MyRepo "https://github.com/rahuljs/SshManager"

[Setup]
; Never change AppId: it is how a new setup finds and upgrades the installed copy.
AppId={{1B90800B-72F9-4E20-B92F-7077D5966755}
AppName={#MyAppName}
AppVersion={#MyVersion}
AppVerName={#MyAppName} {#MyVersion}
AppPublisher=rahuljs
AppPublisherURL={#MyRepo}
AppSupportURL={#MyRepo}/issues
AppUpdatesURL={#MyRepo}/releases
VersionInfoVersion={#MyVersion}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
; Matches the mutex SshManager.exe holds while running, so setup asks to close it first.
AppMutex=SshManager.SingleInstance
CloseApplications=yes
RestartApplications=no
SetupIconFile=..\src\SshManager.App\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
OutputDir={#OutputDir}
OutputBaseFilename=SshManager-Setup-{#MyVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
LicenseFile=..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[Registry]
; "Start with Windows" (set from the app's Settings) is removed on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "SshManager"; Flags: uninsdeletevalue dontcreatekey

[Code]
// Uninstall never touches ~/.ssh (config, keys). It offers to remove the app's own settings folder.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StateDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    StateDir := ExpandConstant('{userappdata}\SshManager');
    if DirExists(StateDir) and not UninstallSilent then
      if MsgBox('Also remove your SSH Manager settings (favourites, recent connections, saved tunnels)?' + #13#10#13#10 +
                'Your SSH config and keys in .ssh are not touched either way.',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(StateDir, True, True, True);
  end;
end;
