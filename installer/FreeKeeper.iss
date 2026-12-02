; FreeKeeper installer — build with Inno Setup 6 (ISCC.exe), or just run ..\build.ps1
#define AppName "FreeKeeper"
#define AppVersion "1.0.0"
#define Publisher "WedgeVault"
#define Website "https://wedgevault.com"
#define SourceUrl "https://github.com/WedgeVault/FreeKeeper"

[Setup]
AppId={{B6E2F1A4-6C1D-4E59-9C1B-3F7E0D8A2C51}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#Publisher}
AppPublisherURL={#Website}
AppSupportURL={#SourceUrl}/issues
AppUpdatesURL={#SourceUrl}/releases
AppCopyright=Copyright (C) 2026 {#Publisher}
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#Publisher}
VersionInfoDescription={#AppName} Setup
VersionInfoCopyright=Copyright (C) 2026 {#Publisher}
DefaultDirName={autopf}\{#AppName}
UsePreviousAppDir=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=FreeKeeperSetup-{#AppVersion}
SetupIconFile=..\src\FreeKeeper.App\Assets\freekeeper.ico
UninstallDisplayIcon={app}\FreeKeeper.exe
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0.17763
WizardStyle=modern
CloseApplications=yes

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\FreeKeeper.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\FreeKeeper.exe"; Tasks: desktopicon

[Run]
; Carries settings, history, blocks and scheduled tasks over from pre-1.0 test builds. Does nothing on a fresh PC.
Filename: "{app}\FreeKeeper.exe"; Parameters: "--migrate"; Flags: runhidden waituntilterminated; StatusMsg: "Finishing setup..."
Filename: "{app}\FreeKeeper.exe"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Lift every launch/internet block FreeKeeper created, undo the Slop Swatter and remove the scheduled clean, so nothing is left behind.
Filename: "{app}\FreeKeeper.exe"; Parameters: "--unblock-all"; Flags: runhidden waituntilterminated; RunOnceId: "FreeKeeperUnblockAll"

; Note: %ProgramData%\FreeKeeper (history + registry backups) is deliberately left in place on uninstall.
