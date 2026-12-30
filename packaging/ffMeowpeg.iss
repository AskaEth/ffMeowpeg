; Inno Setup script for the ffMeowpeg installer.
; Build it through eng\package-installer.ps1, which passes:
;   /DMyAppVersion=<version>  /DMyFileVersion=<numeric version>  /DPayloadDir=<publish dir>
;   /DBrandIconFile=<absolute path to src\FfMeowpeg.App\Assets\Branding\app.ico>
; The payload is the self-contained publish directory made by eng\package-portable.ps1,
; so the portable zip and this installer ship exactly the same files.
;
; Versions and paths are intentionally not hardcoded here: a missing define is a
; compile error instead of a silently wrong installer.

#define MyAppName "ffMeowpeg"
#define MyAppPublisher "YeiJ"
#define MyAppExeName "ffMeowpeg.exe"

#ifndef MyAppVersion
  #pragma error "MyAppVersion is not defined; pass /DMyAppVersion=<version> to ISCC"
#endif

#ifndef MyFileVersion
  #define MyFileVersion MyAppVersion
#endif

#ifndef PayloadDir
  #pragma error "PayloadDir is not defined; pass /DPayloadDir=<publish directory> to ISCC"
#endif

; Wizard and setup.exe icon. The script passes an absolute path; the relative
; fallback resolves against this script's directory (packaging\) for standalone
; compiles. It is the same multi-size ico the application embeds.
#ifndef BrandIconFile
  #define BrandIconFile "..\src\FfMeowpeg.App\Assets\Branding\app.ico"
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#ifndef OutputBaseName
  #define OutputBaseName "ffMeowpeg-" + MyAppVersion + "-win-x64-setup"
#endif

[Setup]
; A fixed AppId keeps upgrades and uninstall entries stable across releases.
AppId={{6A207EE8-5294-447D-9442-ABA2B0051159}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=Copyright (c) 2026 YeiJ
DefaultDirName={autopf}\ffMeowpeg
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseName}
; The wizard, the setup.exe entry in Explorer and the "Apps & features" icon.
SetupIconFile={#BrandIconFile}
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ChangesAssociations=no
VersionInfoVersion={#MyFileVersion}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} {#MyAppVersion} installer

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; PDBs are already absent from the M15 payload; the exclude keeps them out even if
; a future publish is misconfigured. config\ is runtime state, never shipped.
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,config\*"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; The app may have written config\ here when it ran elevated; otherwise config
; lives in %LOCALAPPDATA%\ffMeowpeg and is handled by the prompt below.
Type: filesandordirs; Name: "{app}\config"

[Code]
function HasParameter(const Value: String): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
  begin
    if CompareText(ParamStr(Index), Value) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ConfigDir: String;
  Response: Integer;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  ConfigDir := ExpandConstant('{localappdata}\ffMeowpeg');

  // Silent uninstall (including /VERYSILENT) keeps user settings unless the
  // caller explicitly asks for removal, so unattended upgrades cannot wipe them.
  if HasParameter('/SILENT') or HasParameter('/VERYSILENT') then
  begin
    if HasParameter('/DELETECONFIG') then
      DelTree(ConfigDir, True, True, True);
    Exit;
  end;

  if not DirExists(ConfigDir) then
    Exit;

  Response := MsgBox('是否保留配置？' + #13#10 + #13#10 + '“是”保留 ' + ConfigDir + ' 中的设置；' + #13#10 + '“否”删除该目录及其中的设置。', mbConfirmation, MB_YESNO or MB_DEFBUTTON1);
  if Response = IDNO then
    DelTree(ConfigDir, True, True, True);
end;
