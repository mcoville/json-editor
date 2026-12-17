; Inno Setup script for JSON Editor.
; Build:  ISCC.exe installer\JsonEditor.iss
; Output: installer\output\JsonEditor-Setup-<version>.exe
;
; Keep MyAppVersion in sync with <Version> in
; src\JsonEditor\JsonEditor.App\JsonEditor.App.csproj.

#define MyAppName "JSON Editor"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Mike Coville"
#define MyAppURL "https://github.com/mcoville/json-editor"
#define MyAppExeName "JsonEditor.exe"

[Setup]
AppId={{8F4C2E1A-6B3D-4A7E-9C5F-2D8E1B7A4F63}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\jsoneditor
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
; Per-user install; no admin rights required.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=output
OutputBaseFilename=JsonEditor-Setup-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Icon for the installer itself and shortcuts.
SetupIconFile=..\src\JsonEditor\JsonEditor.App\icon.ico
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
; x64 only (the published exe is win-x64).
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Self-contained single-file publish output.
Source: "..\src\JsonEditor\JsonEditor.App\bin\Release\net10.0-windows\win-x64\publish\JsonEditor.exe"; DestDir: "{app}"; Flags: ignoreversion
; License text.
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Registry]
; User-level registration so JSON Editor appears as a JSON handler and in
; "Open with" lists. No admin rights needed; all entries are user-scoped.
Root: HKCU; Subkey: "Software\Classes\JSONEditor.json"; ValueType: string; ValueName: ""; ValueData: "JSON file"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\JSONEditor.json"; ValueType: string; ValueName: "DefaultIcon"; ValueData: "{app}\{#MyAppExeName},0"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\JSONEditor.json\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\.json\OpenWithProgids"; ValueType: string; ValueName: "JSONEditor.json"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\Applications\{#MyAppExeName}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "JSON Editor"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey

[Code]
// Claim the .json default only when none is set, and release it on uninstall
// if (and only if) it still points at us. A user's explicit choice made via
// Windows Settings lives in FileExts\.json\UserChoice, which we never touch.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Existing: string;
begin
  if CurStep = ssInstall then
  begin
    if not RegQueryStringValue(HKCU, 'Software\Classes\.json', '', Existing) then
      RegWriteStringValue(HKCU, 'Software\Classes\.json', '', 'JSONEditor.json');
  end;
end;

procedure CurUninstallStepChanged(CurStep: TUninstallStep);
var
  Existing: string;
begin
  if CurStep = usUninstall then
  begin
    if RegQueryStringValue(HKCU, 'Software\Classes\.json', '', Existing) then
      if CompareText(Existing, 'JSONEditor.json') = 0 then
        RegDeleteValue(HKCU, 'Software\Classes\.json', '');
  end;
end;

