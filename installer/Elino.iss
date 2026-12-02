; Elino Windows Installer Script (Inno Setup 6)
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{8E3C42A1-4F27-4E95-A93D-00E5B0EL1N01}
AppName=Elino
AppVersion={#AppVersion}
AppVerName=Elino {#AppVersion}
AppPublisher=Elino Project
AppPublisherURL=https://github.com/elino-project/elino
AppSupportURL=https://github.com/elino-project/elino/issues
DefaultDirName={autopf}\Elino
DefaultGroupName=Elino
AllowNoIcons=yes
LicenseFile=..\LICENSE
InfoAfterFile=..\THIRD-PARTY-NOTICES.md
OutputDir={#OutputDir}
OutputBaseFilename=Elino-Setup
SetupIconFile=..\src\Elino.Desktop\Assets\elino.ico
UninstallDisplayIcon={app}\Elino.exe
WizardImageFile=assets\wizard-sidebar.bmp
WizardSmallImageFile=assets\wizard-small.bmp
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
#ifexist "compiler:Languages\Persian.isl"
Name: "persian"; MessagesFile: "compiler:Languages\Persian.isl"
#endif

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "Launch Elino automatically on Windows startup"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\Elino.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\Elino.PrivilegedHelper.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#PublishDir}\cores\*"; DestDir: "{app}\cores"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Elino"; Filename: "{app}\Elino.exe"
Name: "{group}\Reset Elino Network Rules"; Filename: "{app}\Elino.PrivilegedHelper.exe"; Parameters: "--recover"
Name: "{group}\{cm:UninstallProgram,Elino}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Elino"; Filename: "{app}\Elino.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Elino"; ValueData: """{app}\Elino.exe"" --minimized"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\Elino.exe"; Description: "{cm:LaunchProgram,Elino}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\Elino.PrivilegedHelper.exe"; Parameters: "--recover"; Flags: runhidden; RunOnceId: "ElinoRecoverFirewall"

[Code]
procedure CleanupUserProxySnapshot();
var
  DataDir: String;
  RemoveSettings: Boolean;
begin
  DataDir := ExpandConstant('{localappdata}\Elino');
  // Always ensure Windows HKCU ProxyEnable is not left stuck if Elino owned a rollback snapshot
  if FileExists(DataDir + '\proxy-rollback.json') then
  begin
    RegWriteDWordValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Internet Settings', 'ProxyEnable', 0);
    DeleteFile(DataDir + '\proxy-rollback.json');
  end;

  if DirExists(DataDir) then
  begin
    if not UninstallSilent() then
    begin
      RemoveSettings := MsgBox('Do you also want to delete your Elino profiles, subscriptions, and local settings in ' + DataDir + '?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
      if RemoveSettings then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    CleanupUserProxySnapshot();
end;
