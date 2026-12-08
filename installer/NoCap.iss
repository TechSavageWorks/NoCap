; NoCap installer (Inno Setup 6). Per-user install, no admin prompt.
; Built by .github/workflows/release.yml:  iscc /DAppVersion=1.2.3 /DSourceExe=dist\NoCap.exe installer\NoCap.iss
; The in-app updater runs:  NoCap-Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /UPDATEDFROM=<old> /WAITPID=<pid>

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\src\NoCap\bin\Release\net48\NoCap.exe"
#endif

[Setup]
ChangesAssociations=yes
AppId={{6B7E2C41-9D3A-4F58-A1C2-4E0B9F3D7A15}
AppName=NoCap
AppVersion={#AppVersion}
AppVerName=NoCap {#AppVersion}
AppPublisher=TechSavage1989
AppPublisherURL=https://github.com/TechSavage1989/NoCap
AppSupportURL=https://github.com/TechSavage1989/NoCap/issues
AppUpdatesURL=https://github.com/TechSavage1989/NoCap/releases
DefaultDirName={localappdata}\Programs\NoCap
DefaultGroupName=NoCap
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist
OutputBaseFilename=NoCap-Setup
SetupIconFile=..\assets\NoCap.ico
UninstallDisplayIcon={app}\NoCap.exe
UninstallDisplayName=NoCap
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
MinVersion=6.1sp1
CloseApplications=no
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoProductName=NoCap
VersionInfoDescription=NoCap installer

[Registry]
; .nocap projects open in NoCap (per-user, removed on uninstall)
Root: HKCU; Subkey: "Software\Classes\.nocap"; ValueType: string; ValueName: ""; ValueData: "NoCap.Project"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\NoCap.Project"; ValueType: string; ValueName: ""; ValueData: "NoCap project"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\NoCap.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\NoCap.exe,0"
Root: HKCU; Subkey: "Software\Classes\NoCap.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\NoCap.exe"" ""%1"""
; "Open in NoCap Editor" on pictures' right-click menu (this user only)
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\image\shell\NoCap.Edit"; ValueType: string; ValueName: ""; ValueData: "Open in NoCap Editor"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\image\shell\NoCap.Edit"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\NoCapEditor.ico"",0"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\image\shell\NoCap.Edit\command"; ValueType: string; ValueName: ""; ValueData: """{app}\NoCap.exe"" --editor ""%1"""

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "NoCap.exe"; Flags: ignoreversion
Source: "..\assets\NoCapEditor.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\assets\NoCapLibrary.ico"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\NoCap"; Filename: "{app}\NoCap.exe"
Name: "{group}\NoCap Editor"; Filename: "{app}\NoCap.exe"; Parameters: "--editor"; Comment: "Open, edit and save any picture"; IconFilename: "{app}\NoCapEditor.ico"; AppUserModelID: "TechSavage1989.NoCap.Editor"
Name: "{group}\NoCap Library"; Filename: "{app}\NoCap.exe"; Parameters: "--library"; Comment: "Find, search and tag your captures"; IconFilename: "{app}\NoCapLibrary.ico"; AppUserModelID: "TechSavage1989.NoCap.Library"
Name: "{userdesktop}\NoCap"; Filename: "{app}\NoCap.exe"; Tasks: desktopicon

[Run]
; Windows 11: "Open in NoCap Editor" on File Explorer's short menu too, through NoCap's sparse package (built into NoCap.exe,
; with this folder as its external location). Never fails setup: NoCap logs why when Windows doesn't take it.
; Remove the registered package first, from PowerShell (outside the package): a NoCap.exe started while the package is
; registered runs inside it, Windows then defers the change and finishes it without the external location, and every start
; of NoCap fails with "Install failed" (v0.1.99). This also clears a package left in that state.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command ""Get-AppxPackage -Name 'TechSavageWorks.NoCap.ExplorerMenu' | Remove-AppxPackage"""; StatusMsg: "Adding Open in NoCap Editor to File Explorer..."; Flags: runhidden waituntilterminated 64bit; MinVersion: 10.0.22000
Filename: "{app}\NoCap.exe"; Parameters: "--explorer-package register"; StatusMsg: "Adding Open in NoCap Editor to File Explorer..."; Flags: runhidden waituntilterminated; MinVersion: 10.0.22000
; interactive install: offer to start NoCap
Filename: "{app}\NoCap.exe"; Description: "Start NoCap"; Flags: nowait postinstall skipifsilent
; silent update from the app: reopen it and tell it which version it came from
Filename: "{app}\NoCap.exe"; Parameters: "--updated {param:UPDATEDFROM|0.0.0}"; Flags: nowait; Check: UpdatingFromApp

[UninstallRun]
Filename: "{cmd}"; Parameters: "/C taskkill /IM NoCap.exe /F"; Flags: runhidden; RunOnceId: "StopNoCap"
; Windows 11: remove the File Explorer package (from PowerShell, which isn't part of the package, so Windows has nothing of it to close)
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command ""Get-AppxPackage -Name 'TechSavageWorks.NoCap.ExplorerMenu' | Remove-AppxPackage"""; Flags: runhidden 64bit; RunOnceId: "RemoveExplorerMenu"; MinVersion: 10.0.22000

[Code]
function OpenMutex(dwDesiredAccess: Cardinal; bInheritHandle: Boolean; lpName: String): THandle;
  external 'OpenMutexW@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

const
  SYNCHRONIZE = $00100000;

function NoCapRunning(): Boolean;
var
  h: THandle;
begin
  h := OpenMutex(SYNCHRONIZE, False, 'Local\NoCap.SingleInstance.v1');
  Result := h <> 0;
  if Result then CloseHandle(h);
end;

function UpdatingFromApp(): Boolean;
begin
  Result := WizardSilent() and (ExpandConstant('{param:UPDATEDFROM|}') <> '');
end;

function InitializeSetup(): Boolean;
var
  i: Integer;
begin
  Result := True;
  { the app passes /WAITPID when it starts an update; wait up to 30 s for it to close }
  for i := 1 to 60 do
  begin
    if not NoCapRunning() then Exit;
    Sleep(500);
  end;
  if WizardSilent() then
  begin
    Result := False;
    Exit;
  end;
  while NoCapRunning() do
  begin
    if MsgBox('NoCap is still running. Close it from its tray icon, then click OK to continue.', mbInformation, MB_OKCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  { the app's "Start with Windows" setting writes this value; remove it with the app }
  if CurUninstallStep = usPostUninstall then
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'NoCap');
end;
