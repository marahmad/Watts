; Inno Setup 6 script for Wrenone Watts Single-File Windows x64 Installer
; Compile after running scripts\package-release.ps1 (uses ..\publish\win-x64\*)

#define MyAppName "Wrenone Watts"
#ifndef MyAppVersion
  #define MyAppVersion "2.1.0"
#endif
#ifndef MyRuntime
  #define MyRuntime "win-x64"
#endif
#define MyAppPublisher "Wrenone"
#define MyAppURL "https://wrenone.com"
#define MyAppExeName "WrenoneWatts.exe"

[Setup]
AppId={{8D4F5B84-21C7-4A4E-B8DE-0E5F93D1A120}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL=https://github.com/marahmad/Wrenone-Watts/issues
AppUpdatesURL=https://github.com/marahmad/Wrenone-Watts/releases
AppCopyright=Copyright (c) 2026 {#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=WrenoneWatts-v{#MyAppVersion}-Setup-{#MyRuntime}
SetupIconFile=..\src\WrenoneWatts\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
#if MyRuntime == "win-arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#elif MyRuntime == "win-x86"
ArchitecturesAllowed=x86compatible
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
PrivilegesRequired=lowest

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\publish\{#MyRuntime}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
