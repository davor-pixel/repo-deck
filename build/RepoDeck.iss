; Inno Setup 6 script for RepoDeck (per-user installer, no administrator rights).
;
; Build it with build\publish.ps1, or by hand after publishing:
;   ISCC.exe /DAppVersion=0.1.0 build\RepoDeck.iss
;
; It expects artifacts\publish\RepoDeck.exe and repodeck-cli.exe (made by publish.ps1) and writes
; artifacts\RepoDeck-<version>-setup.exe.
;
; Uninstall removes the program only. Your settings in %APPDATA%\RepoDeck are left in place.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#define AppName "RepoDeck"
#define AppExe "RepoDeck.exe"

[Setup]
; Keep this AppId the same in every version: it is how Windows knows an update is the same app.
AppId={{6E1B7C52-4D0A-4F6B-9B7E-2C5A8D3F1E94}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=davor-pixel
AppPublisherURL=https://github.com/davor-pixel/repo-deck
AppSupportURL=https://github.com/davor-pixel/repo-deck/issues
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=..\LICENSE
OutputDir=..\artifacts
OutputBaseFilename=RepoDeck-{#AppVersion}-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#AppExe}
; Close a running RepoDeck before replacing the file, and start it again afterwards.
CloseApplications=yes
RestartApplications=yes
#if FileExists(SourcePath + "..\src\RepoDeck\Assets\RepoDeck.ico")
SetupIconFile=..\src\RepoDeck\Assets\RepoDeck.ico
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "..\artifacts\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\publish\repodeck-cli.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start {#AppName}"; Flags: nowait postinstall skipifsilent
