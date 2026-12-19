; AhsAnnotate installer (Inno Setup 6)
;
; Per-user install (no admin) into {localappdata}\Programs\AhsAnnotate,
; so the in-app exe-replace auto-update keeps working without elevation.
;
; Build (from the repo root, after publishing the portable exe to publish\):
;   ISCC.exe /DSourceExe=publish\AhsAnnotate.exe installer\AhsAnnotate.iss
; SourceExe is resolved relative to this script's folder when relative;
; the default below expects ..\publish\AhsAnnotate.exe (repo-root publish\).
; Output: installer\Output\AhsAnnotate-Setup.exe

#ifndef SourceExe
  #define SourceExe "..\publish\AhsAnnotate.exe"
#endif
#ifndef AppVersion
  #define AppVersion "0.4.0"
#endif

#define AppName "AhsAnnotate"
#define AppPublisher "AhsAn (Ahsanul Haque)"
#define AppExeName "AhsAnnotate.exe"
#define AppUrl "https://github.com/Ahsann4567/AhsAnnotate"

[Setup]
; Stable AppId: keep this GUID forever so upgrades/uninstall match.
AppId={{8F3A2C41-6B7D-4E9A-9C15-2D5E7A1B4F60}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Setup
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}.0

; Per-user: no admin prompt, installs under the user's LocalAppData.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
UsePreviousAppDir=yes
UsePreviousGroup=yes
UsePreviousTasks=yes

LicenseFile=..\LICENSE
SetupIconFile=..\Assets\AhsAnnotate.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
OutputDir=Output
OutputBaseFilename=AhsAnnotate-Setup
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

; Updating over a running copy: ask Windows Restart Manager to close the
; app gracefully (it autosaves), then offer to relaunch after install.
CloseApplications=yes
CloseApplicationsFilter={#AppExeName}
RestartApplications=yes
AllowCancelDuringInstall=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &Desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: checkedonce
Name: "pdfopenwith"; Description: "Add AhsAnnotate to the PDF and .ahsa project ""Open with"" menus (does not change your default PDF app)"; GroupDescription: "Integration:"; Flags: checkedonce

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "{#AppExeName}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExeName}"; Comment: "Your page. Your zoom. Your ink."
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExeName}"; Comment: "Your page. Your zoom. Your ink."; Tasks: desktopicon

[Registry]
; PDF "Open with" registration (per-user, same keys the app itself writes).
; This only adds AhsAnnotate to the Open with list; the default PDF app
; is never changed. Removed on uninstall.
Root: HKCU; Subkey: "Software\Classes\AhsAnnotate.PDF"; ValueType: string; ValueName: ""; ValueData: "PDF document (AhsAnnotate)"; Flags: uninsdeletekey; Tasks: pdfopenwith
Root: HKCU; Subkey: "Software\Classes\AhsAnnotate.PDF\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"",0"; Flags: uninsdeletekey; Tasks: pdfopenwith
Root: HKCU; Subkey: "Software\Classes\AhsAnnotate.PDF\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""; Flags: uninsdeletekey; Tasks: pdfopenwith
Root: HKCU; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "AhsAnnotate.PDF"; ValueData: ""; Flags: uninsdeletevalue; Tasks: pdfopenwith
; .ahsa project "Open with" registration (per-user, same pattern).
Root: HKCU; Subkey: "Software\Classes\AhsAnnotate.Project"; ValueType: string; ValueName: ""; ValueData: "AhsAnnotate project (editable annotations)"; Flags: uninsdeletekey; Tasks: pdfopenwith
Root: HKCU; Subkey: "Software\Classes\AhsAnnotate.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"",0""; Flags: uninsdeletekey; Tasks: pdfopenwith
Root: HKCU; Subkey: "Software\Classes\AhsAnnotate.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""; Flags: uninsdeletekey; Tasks: pdfopenwith
Root: HKCU; Subkey: "Software\Classes\.ahsa\OpenWithProgids"; ValueType: string; ValueName: "AhsAnnotate.Project"; ValueData: ""; Flags: uninsdeletevalue; Tasks: pdfopenwith

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Leftover update-swap backup, if an update was interrupted.
Type: files; Name: "{app}\{#AppExeName}.old"
