; OBShadow setup wizard. Built by .github/workflows/release.yml, or locally with:
;   iscc /DAppVersion=0.7.0 /DSourceExe=path\to\OBShadow.exe installer\OBShadow.iss
; It installs for the current user only (no admin needed for the wizard itself), into the same
; folder the app's own setup uses, so the in-app updater and "Set up again" keep working.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\bin\Release\net48\OBShadow.exe"
#endif

[Setup]
; must match Installer.AppId in src/Installer.cs
AppId={{8F3B6A52-3C1E-4C8B-9E0A-5D2F7B41C6A9}
AppName=OBShadow
AppVersion={#AppVersion}
AppVerName=OBShadow {#AppVersion}
AppPublisher=Limpingg
AppPublisherURL=https://github.com/Limpingg/OBShadow
AppSupportURL=https://github.com/Limpingg/OBShadow/issues
AppUpdatesURL=https://github.com/Limpingg/OBShadow/releases
DefaultDirName={localappdata}\OBShadow
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=no
PrivilegesRequired=lowest
UninstallDisplayName=OBShadow
UninstallDisplayIcon={app}\OBShadow.exe
OutputDir=..\dist
OutputBaseFilename=OBShadow-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; the tray app keeps OBShadow.exe open, so let the wizard close it before copying
CloseApplications=force
RestartApplications=no
MinVersion=10.0

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion

[Run]
; the app's own setup does the real work: OBS install or update, the profile, hotkeys, the tray at login
Filename: "{app}\OBShadow.exe"; Parameters: "--setup"; Description: "Set up OBS and start OBShadow"; Flags: postinstall nowait skipifsilent
Filename: "{app}\OBShadow.exe"; Parameters: "--setup --quiet"; Flags: runhidden waituntilterminated; Check: WizardSilent
; the wizard closed the tray to replace it, so it comes back even when the setup box above is unticked
Filename: "{app}\OBShadow.exe"; Parameters: "--tray"; Flags: nowait runasoriginaluser; Check: not WizardSilent

[UninstallRun]
; puts OBS and Windows back the way they were and removes the OBShadow profile. clips are kept.
Filename: "{app}\OBShadow.exe"; Parameters: "--remove --quiet"; RunOnceId: "RemoveOBShadow"; Flags: runhidden waituntilterminated

[UninstallDelete]
Type: filesandordirs; Name: "{app}\update"
; files the app writes while running. settings, upload history and the obs config backup stay in case of a reinstall
Type: files; Name: "{app}\command.txt"
Type: files; Name: "{app}\command.txt.tmp"
Type: files; Name: "{app}\status.txt"
Type: files; Name: "{app}\levels.txt"
Type: files; Name: "{app}\channel-apps.txt"
Type: files; Name: "{app}\elevated.result"
Type: files; Name: "{app}\setup.log"
Type: files; Name: "{app}\settings.json.tmp"
