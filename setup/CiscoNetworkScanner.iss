#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#define MyAppName "Cisco Network Scanner"
#define MyAppPublisher "Eslamifar"
#define MyAppURL "https://github.com/eslamifar/cisconetscanner"
#define MyAppExeName "CiscoTopology.WinForms.exe"

[Setup]
AppId={{A4D7F885-DA51-42E5-9723-35659615EB23}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases/latest
DefaultDirName={autopf}\Cisco Network Scanner
DefaultGroupName=Cisco Network Scanner
DisableProgramGroupPage=yes
OutputDir=..\artifacts
OutputBaseFilename=CiscoNetworkScanner-{#MyAppVersion}-win-x64-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\assets\branding\CiscoNetworkScanner.ico
VersionInfoVersion={#MyAppVersion}.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=Cisco network discovery and client port scanner

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "seed\ieee-oui.csv"; DestDir: "{app}\Registries"; DestName: "ieee-oui.csv"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Cisco Network Scanner"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\Cisco Network Scanner"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch Cisco Network Scanner"; Flags: nowait postinstall skipifsilent

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{A4D7F885-DA51-42E5-9723-35659615EB23}_is1';

var
  InstalledVersion: string;
  InstallAction: Integer;

function NextVersionPart(var Version: string): Integer;
var
  Separator: Integer;
  Part: string;
begin
  Separator := Pos('.', Version);
  if Separator = 0 then
  begin
    Part := Version;
    Version := '';
  end
  else
  begin
    Part := Copy(Version, 1, Separator - 1);
    Delete(Version, 1, Separator);
  end;
  Result := StrToIntDef(Part, 0);
end;

function CompareVersions(LeftVersion, RightVersion: string): Integer;
var
  Index: Integer;
  LeftPart, RightPart: Integer;
begin
  Result := 0;
  for Index := 1 to 4 do
  begin
    LeftPart := NextVersionPart(LeftVersion);
    RightPart := NextVersionPart(RightVersion);
    if LeftPart > RightPart then
    begin
      Result := 1;
      Exit;
    end;
    if LeftPart < RightPart then
    begin
      Result := -1;
      Exit;
    end;
  end;
end;

function FindInstalledVersion(var Version: string): Boolean;
begin
  Result := RegQueryStringValue(HKLM64, UninstallKey, 'DisplayVersion', Version) or
    RegQueryStringValue(HKLM32, UninstallKey, 'DisplayVersion', Version) or
    RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', Version);
end;

procedure InitializeWizard;
var
  Comparison: Integer;
begin
  InstallAction := 0;
  if FindInstalledVersion(InstalledVersion) then
  begin
    Comparison := CompareVersions('{#MyAppVersion}', InstalledVersion);
    if Comparison > 0 then
      InstallAction := 1
    else if Comparison = 0 then
      InstallAction := 2
    else
      InstallAction := 3;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID <> wpReady then
    Exit;

  case InstallAction of
    1:
      begin
        WizardForm.NextButton.Caption := '&Upgrade';
        WizardForm.ReadyLabel.Caption := 'Setup is ready to upgrade Cisco Network Scanner from ' +
          InstalledVersion + ' to {#MyAppVersion}.';
      end;
    2:
      begin
        WizardForm.NextButton.Caption := '&Repair';
        WizardForm.ReadyLabel.Caption := 'Cisco Network Scanner {#MyAppVersion} is already installed. ' +
          'Setup is ready to repair or reinstall this version.';
      end;
    3:
      begin
        WizardForm.NextButton.Caption := '&Downgrade';
        WizardForm.ReadyLabel.Caption := 'A newer Cisco Network Scanner version (' + InstalledVersion +
          ') is installed. Setup is ready to downgrade it to {#MyAppVersion}.';
      end;
  else
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and (InstallAction = 3) then
    Result := MsgBox('A newer version (' + InstalledVersion + ') is currently installed.' + #13#10 + #13#10 +
      'Continuing will downgrade Cisco Network Scanner to {#MyAppVersion}. Continue?',
      mbConfirmation, MB_YESNO) = IDYES;
end;
