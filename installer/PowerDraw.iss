; PowerDraw installer (Inno Setup 6).
;
; Installs for the current user only: no admin rights, into %LOCALAPPDATA%\Programs\PowerDraw, with a Start menu
; shortcut, an optional desktop shortcut and an uninstaller in Settings > Apps.
;
; The app's own data (settings, recordings, crash and hardware reports) lives in %LOCALAPPDATA%\PowerDraw, a
; different folder, so uninstalling or upgrading never touches it.
;
; Built by .github/workflows/release.yml after "dotnet publish":
;   ISCC.exe /DAppVersion=0.5.0 /DFileVersion=0.5.0 /DArch=x64 /DSourceDir=..\publish\win-x64 /O..\dist installer\PowerDraw.iss

#ifndef AppVersion
  #define AppVersion "0.0.0-dev"
#endif
#ifndef FileVersion
  #define FileVersion "0.0.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\win-" + Arch
#endif

[Setup]
; Never change AppId: Windows uses it to recognise PowerDraw, so a newer installer upgrades the old install
; (and a future Velopack-based version can find and remove this one).
AppId={{52478D01-223C-494F-AEB0-9B99C22076A6}
AppName=PowerDraw
AppVersion={#AppVersion}
AppVerName=PowerDraw {#AppVersion}
AppPublisher=skywalker20006
AppPublisherURL=https://github.com/skywalker20006/Powerdraw
AppSupportURL=https://github.com/skywalker20006/Powerdraw/issues
AppUpdatesURL=https://github.com/skywalker20006/Powerdraw/releases
VersionInfoVersion={#FileVersion}
VersionInfoProductName=PowerDraw
VersionInfoDescription=PowerDraw installer

; Per-user install: {autopf} is %LOCALAPPDATA%\Programs when not running as admin.
PrivilegesRequired=lowest
DefaultDirName={autopf}\PowerDraw
DisableProgramGroupPage=yes
; Always its own folder: [InstallDelete] below empties {app} on upgrade, which must never be a folder the user picked.
DisableDirPage=yes
DisableReadyPage=yes
UsePreviousAppDir=yes

#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.19041

SetupIconFile=..\src\PowerDraw\Assets\PowerDraw.ico
UninstallDisplayIcon={app}\PowerDraw.exe
UninstallDisplayName=PowerDraw
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=PowerDraw-{#AppVersion}-Setup-{#Arch}

; If PowerDraw is running during an upgrade or uninstall, offer to close it (and reopen it afterwards).
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; On upgrade, clear out the previous version's files first so no stale DLLs are left behind.
; Only the app's own folder: the user's data is elsewhere.
Type: filesandordirs; Name: "{app}\*"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\PowerDraw"; Filename: "{app}\PowerDraw.exe"; Comment: "Live power-flow monitor"
Name: "{autodesktop}\PowerDraw"; Filename: "{app}\PowerDraw.exe"; Comment: "Live power-flow monitor"; Tasks: desktopicon

[Run]
Filename: "{app}\PowerDraw.exe"; Description: "{cm:LaunchProgram,PowerDraw}"; Flags: nowait postinstall skipifsilent
