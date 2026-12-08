; Inno Setup 6 script for Watts Single-File Windows x64 Installer
; Compile after running scripts\package-release.ps1 (uses ..\publish\win-x64\*)

#define MyAppName "Watts"
#ifndef MyAppVersion
  #define MyAppVersion "2.1.0"
#endif
#ifndef MyRuntime
  #define MyRuntime "win-x64"
#endif
#define MyAppPublisher "Wrenone"
#define MyAppURL "https://github.com/marahmad/Watts"
#define MyAppExeName "Watts.exe"

[Setup]
AppId={{8D4F5B84-21C7-4A4E-B8DE-0E5F93D1A120}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}.0
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL=https://github.com/marahmad/Watts/issues
AppUpdatesURL=https://github.com/marahmad/Watts/releases
AppCopyright=Copyright (c) 2026 {#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=Watts-v{#MyAppVersion}-Setup-{#MyRuntime}
SetupIconFile=..\src\Watts\Assets\AppIcon.ico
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

[InstallDelete]
Type: files; Name: "{app}\WrenoneWatts.exe"
Type: files; Name: "{app}\WrenoneWatts.dll"
Type: files; Name: "{app}\WrenoneWatts.pri"
Type: files; Name: "{app}\WrenoneWatts.deps.json"
Type: files; Name: "{app}\WrenoneWatts.runtimeconfig.json"
Type: files; Name: "{group}\Wrenone Watts.lnk"
Type: files; Name: "{autodesktop}\Wrenone Watts.lnk"

[Files]
Source: "..\publish\{#MyRuntime}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
