; SSD Watchdog - per-user Inno Setup installer (ticket 9).
;
; Build (from the repo root, after a Release publish):
;   iscc /DMyAppVersion=0.1.0 installer\ssd-watchdog.iss
;
; The release workflow (.github/workflows/release.yml) does the same with the
; version taken from the git tag. Output: artifacts\SSDWatchdog-<version>-setup.exe
;
; Design per the spec ("Distribution and updates") and the exploration notes:
;   - PrivilegesRequired=lowest: the installer NEVER asks for admin rights;
;     it installs into the current user's Program Files folder ({autopf} maps
;     to the per-user folder in non-admin mode). Core detection needs no
;     elevation either, so the whole experience is per-user.
;   - No start-with-Windows here on purpose: the app offers that toggle on
;     first run (HKCU Run key, no admin) - see src/SsdWatchdog/Startup.
;   - x64 only (ADR-0001): ArchitecturesAllowed blocks other systems.
;     "x64compatible" = x64 Windows (and arm64 Windows, where the x64 exe runs
;     under emulation); the plain "x64" identifier is deprecated in Inno 7.

#define RepoRoot ".."
#define MyAppName "SSD Watchdog"
#define MyAppPublisher "OnlyHelion"
#define MyAppURL "https://github.com/OnlyHelion/ssd-watchdog"
#define MyAppExeName "ssd-watchdog.exe"

; Version comes from the command line (/DMyAppVersion=x.y.z); the default
; keeps local builds working without arguments.
#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif

[Setup]
; NOTE: AppId must stay stable across versions so upgrades replace installs.
AppId={{C5425D65-1D58-4FA4-8467-EA620DB4ABD6}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
LicenseFile={#RepoRoot}\LICENSE
OutputDir={#RepoRoot}\artifacts
OutputBaseFilename=SSDWatchdog-{#MyAppVersion}-setup
Compression=lzma2
WizardStyle=modern
SetupIconFile={#RepoRoot}\assets\ssd-watchdog.ico
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
; Per-user install: no uninstall prompt for other users, quiet-friendly.
UninstallDisplayName={#MyAppName}

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
; The self-contained single-file publish (ticket 2 project settings).
Source: "{#RepoRoot}\src\SsdWatchdog\bin\Release\net10.0-windows10.0.17763\win-x64\publish\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#RepoRoot}\README.md"; DestDir: "{app}"; Flags: ignoreversion
; Drive-health bundle (ticket 5): smartmontools 7.5 (GPL-2.0-or-later, license +
; source pointer inside) beside the exe - smartctl reads drivedb.h from its own
; directory, so the whole subfolder travels together.
Source: "{#RepoRoot}\src\SsdWatchdog\bin\Release\net10.0-windows10.0.17763\win-x64\publish\smartmontools\*"; DestDir: "{app}\smartmontools"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; AppUserModelID must match the process AUMID the app sets for its toasts
; (AnomalyToastSink.AppUserModelId) so Start menu/taskbar grouping and toast
; identity line up. The uninstaller is a different app - no stamp there.
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; AppUserModelID: "OnlyHelion.SsdWatchdog"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; AppUserModelID: "OnlyHelion.SsdWatchdog"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent