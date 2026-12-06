; AERIX installer (Inno Setup 6).
; Build: run installer\build.ps1, which publishes the app and then compiles this script.
;
; Installs per user (no administrator prompt) into %LocalAppData%\Programs\AERIX, like most modern apps.
; The person can still choose "Install for all users" in the first screen, which then asks for admin.

#define AppName "AERIX"
#define AppVersion "0.1.0"
#define AppExe "AERIX.exe"

[Setup]
AppId={{6F3B2C1E-8A4D-4F7B-9C2E-AE21A7E1D0B5}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=AERIX
AppComments=Free, lightweight and reversible Windows gaming optimizer.
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist\installer
OutputBaseFilename=AERIX-Setup-{#AppVersion}
SetupIconFile=..\src\Aerix.App\Assets\aerix.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "..\dist\AERIX\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Only removes AERIX's own "Launch at sign-in" value on uninstall; never creates it.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "AERIX"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch AERIX"; Flags: nowait postinstall skipifsilent

[Code]
// Settings AERIX changed stay changed after uninstalling. Remind the person how to undo them first,
// and keep AERIX's data folder (it holds the backups needed to restore them).
function InitializeUninstall(): Boolean;
begin
  Result := MsgBox('Before uninstalling: any Windows, game or NVIDIA settings AERIX changed stay as they are.' + #13#10 + #13#10 +
    'To undo them first, cancel, open AERIX and use Optimization > Maintenance > Restore everything.' + #13#10 + #13#10 +
    'Continue uninstalling AERIX?', mbConfirmation, MB_YESNO) = IDYES;
end;
