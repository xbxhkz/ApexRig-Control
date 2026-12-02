; ApexRig-Control installer (Inno Setup 6). Built by tools/Build-Release.ps1:
;   ISCC.exe /DAppVersion=0.4.0 /DPublishDir=<folder with the exe and docs> /O<out dir> installer\ApexRig-Control.iss
; Installs a folder (not single-file) publish per-machine. Never writes portable.flag, so installed copies keep data in %ProgramData%\ApexRig-Control.
; Uninstalling never reverts tweaks.

#ifndef AppVersion
  #error Pass /DAppVersion=x.y.z
#endif
#ifndef PublishDir
  #error Pass /DPublishDir=<folder>
#endif

[Setup]
AppId={{6F3C2A1E-8B47-4D2E-9F1A-3C5B7E9D2A41}
AppName=ApexRig-Control
AppVersion={#AppVersion}
AppVerName=ApexRig-Control {#AppVersion}
AppPublisher=ApexRig-Control contributors
AppPublisherURL=https://github.com/xbxhkz/ApexRig-Control
DefaultDirName={autopf}\ApexRig-Control
DefaultGroupName=ApexRig-Control
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.26100
CloseApplications=yes
RestartApplications=no
LicenseFile=..\LICENSE
OutputBaseFilename=ApexRig-Control-{#AppVersion}-setup-x64
UninstallDisplayIcon={app}\ApexRig-Control.exe
SetupIconFile=..\src\ApexRig.App\Resources\ApexRig.ico
UninstallDisplayName=ApexRig-Control
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; A normal (not single-file) self-contained publish: the always-elevated app loads its code from this admin-only
; folder, never from a self-extraction folder in the user's %TEMP%. Includes LICENSE, README and notices.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\ApexRig-Control"; Filename: "{app}\ApexRig-Control.exe"
Name: "{autodesktop}\ApexRig-Control"; Filename: "{app}\ApexRig-Control.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ApexRig-Control.exe"; Description: "{cm:LaunchProgram,ApexRig-Control}"; Flags: nowait postinstall skipifsilent shellexec

[Code]
function InitializeUninstall(): Boolean;
begin
  Result := True;
  if not UninstallSilent then
    Result := MsgBox('Uninstalling doesn''t undo your tweaks. To put Windows back, open ApexRig-Control and use ' +
      'History & Restore ' + #8594 + ' Revert all before uninstalling.' + #13#10#13#10 + 'Continue uninstalling?',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // Silent uninstalls always keep the data (change history, settings, saved requests).
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
    if MsgBox('Keep your change history and settings?' + #13#10#13#10 +
        'Keeping them lets a future install of ApexRig-Control still undo the changes it recorded.',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON1) = IDNO then
      DelTree(ExpandConstant('{commonappdata}\ApexRig-Control'), True, True, True);
end;
