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
