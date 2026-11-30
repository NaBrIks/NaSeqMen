#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef StageDir
  #define StageDir "..\.publish\stage\app"
#endif
#ifndef OutputDir
  #define OutputDir "..\.publish\release"
#endif

[Setup]
AppId={{8F6E2C59-4D1B-4A89-9E73-1C6F72E4A810}
AppName=NaSeqMen
AppVersion={#AppVersion}
AppVerName=NaSeqMen v{#AppVersion}
AppPublisher=NaBrIks
AppPublisherURL=https://github.com/NaBrIks/NaSeqMen
AppSupportURL=https://github.com/NaBrIks/NaSeqMen/issues
AppUpdatesURL=https://github.com/NaBrIks/NaSeqMen/releases
DefaultDirName={autopf}\NaSeqMen
DefaultGroupName=NaSeqMen
AllowNoIcons=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=NaSeqMen-v{#AppVersion}-win-x64-setup
SetupIconFile=..\src\NaSeqMen.Host\app.ico
UninstallDisplayIcon={app}\NaSeqMen.Host.exe
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern dark
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "Start NaSeqMen silently in system tray on Windows logon"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\NaSeqMen"; Filename: "{app}\NaSeqMen.Host.exe"; IconFilename: "{app}\NaSeqMen.Host.exe"
Name: "{group}\{cm:UninstallProgram,NaSeqMen}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\NaSeqMen"; Filename: "{app}\NaSeqMen.Host.exe"; IconFilename: "{app}\NaSeqMen.Host.exe"; Tasks: desktopicon
Name: "{userstartup}\NaSeqMen"; Filename: "{app}\NaSeqMen.Host.exe"; Parameters: "--no-browser"; IconFilename: "{app}\NaSeqMen.Host.exe"; Tasks: autostart

[Run]
Filename: "{app}\NaSeqMen.Host.exe"; Description: "{cm:LaunchProgram,NaSeqMen}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "taskkill"; Parameters: "/F /IM NaSeqMen.Host.exe"; Flags: runhidden; RunOnceId: "KillNaSeqMenOnUninstall"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';
  Exec('taskkill.exe', '/F /IM NaSeqMen.Host.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;
