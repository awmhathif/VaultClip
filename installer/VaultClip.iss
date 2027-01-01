#ifndef AppVersion
  #define AppVersion "1.1.1"
#endif

#define AppName "VaultClip"
#define AppPublisher "VaultClip"
#define AppURL "https://github.com/awmhathif/VaultClip"
#define AppExeName "VaultClip.exe"
#define AppMutexName "Local\VaultClip_SingleInstance_Mutex_v1"

[Setup]
AppId={{7D3B44E2-8C2F-4A9E-9A41-5E1B82C0D9F4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=VaultClip-v{#AppVersion}-Setup
SetupIconFile=icon.ico
UninstallDisplayIcon={app}\icon.ico
UninstallDisplayName={#AppName}
AppMutex={#AppMutexName}
CloseApplications=yes
RestartApplications=no
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Installer (Self-contained .NET 10 LTS)
LicenseFile=..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "autostart"; Description: "Start automatically with &Windows (tray mode)"; GroupDescription: "Startup:"

[Files]
Source: "..\publish\self-contained-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "Uninstall.exe"
Source: "icon.ico"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Parameters: "--full"; WorkingDir: "{app}"; IconFilename: "{app}\icon.ico"; Comment: "VaultClip — Encrypted Clipboard Manager (Win+V)"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Parameters: "--full"; WorkingDir: "{app}"; IconFilename: "{app}\icon.ico"; Comment: "VaultClip — Encrypted Clipboard Manager (Win+V)"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "VaultClip"; ValueData: """{app}\{#AppExeName}"" --minimized"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
procedure RequestGracefulExit();
var
  ExePath: string;
  ResultCode: Integer;
begin
  ExePath := ExpandConstant('{localappdata}\Programs\{#AppName}\{#AppExeName}');
  if FileExists(ExePath) then
  begin
    Exec(ExePath, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(450);
  end;
end;

function InitializeSetup(): Boolean;
begin
  RequestGracefulExit();
  Result := True;
end;

function InitializeUninstall(): Boolean;
begin
  RequestGracefulExit();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  VaultDir: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    VaultDir := ExpandConstant('{localappdata}\VaultClip');
    if (not UninstallSilent) and DirExists(VaultDir) then
    begin
      if MsgBox('Also delete your encrypted clipboard history?' + #13#10 + #13#10 + VaultDir + #13#10 + #13#10 + 'Choose No to keep it safe.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(VaultDir, True, True, True);
    end;
  end;
end;
