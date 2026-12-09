; Dynamic Notch setup (Inno Setup 6.3+). Build it with scripts\make-installer.ps1, which passes:
;   /DAppVersion=2.11.0  /DX64Dir=<win-x64 publish folder>  /DArm64Dir=<win-arm64 publish folder>  /DOutputDir=<folder>
;   /DIdentityDir=<folder with DynamicNotch-Identity.msix and .cer, from scripts\make-identity-package.ps1>
;
; One per-user setup for both architectures: installs to %LocalAppData%\Programs\DynamicNotch (the folder the in-app
; updater then updates in place), adds a Start menu entry and an uninstall entry, and can turn on Start with Windows
; (the same HKCU Run value the app's own toggle uses). Settings live in %LocalAppData%\DynamicNotch and are kept on
; uninstall.
;
; App notifications: Windows only lets apps with package identity read notifications. The "notifications" task registers
; a small signed identity package against the install folder (installer\identity.ps1), so the exe gets that identity
; while staying an ordinary per-user install. The first time, Windows has to trust the package's certificate
; machine-wide, which asks for administrator permission once (UAC); everything else needs no admin rights.
;
; Notch Link: the "notchlink" task adds a Windows Firewall rule (inbound TCP 52525 for the installed exe, Private and
; Domain networks only) so the phone app can connect. Adding or removing a firewall rule needs administrator
; permission, so this asks once (UAC); say no and the app can still add it later from Settings > Notch Link. The rule
; name must match FirewallRule.RuleName in the app (srcDynamicNotch.WinUIServicesNotchLinkFirewallRule.cs).

#ifndef AppVersion
  #error Pass /DAppVersion=x.y.z (scripts\make-installer.ps1 does this)
#endif
#ifndef X64Dir
  #error Pass /DX64Dir=<win-x64 publish folder>
#endif
#ifndef Arm64Dir
  #error Pass /DArm64Dir=<win-arm64 publish folder>
#endif
#ifndef IdentityDir
  #error Pass /DIdentityDir=<folder with DynamicNotch-Identity.msix and .cer>
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

#define AppName "Dynamic Notch"
#define AppExe "DynamicNotch.exe"
#define RepoUrl "https://github.com/Bll4z3/dynamic-notch"

[Setup]
; Never change AppId: it ties upgrades and the uninstall entry together.
AppId={{B387B9C9-A34C-47BD-91BE-32545EDE5C96}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Bll4z3
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\DynamicNotch
; Fixed folder: the uninstaller removes it whole (files the in-app updater added included), so it must never be a
; folder the user picked that holds other things.
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible or arm64
ArchitecturesInstallIn64BitMode=x64compatible or arm64
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=DynamicNotch-Setup-v{#AppVersion}
SetupIconFile=..\src\DynamicNotch.WinUI\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
; The app is stopped in [Code] instead (it lives in the tray, so Restart Manager can't close it cleanly).
CloseApplications=no
RestartApplications=no

[Tasks]
Name: "startup"; Description: "Start {#AppName} when I sign in to Windows"
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "notifications"; Description: "Show app notifications in the notch (Windows asks for administrator permission once)"
Name: "notchlink"; Description: "Let your phone connect for Notch Link through Windows Firewall (Windows asks for administrator permission)"

[Files]
; Arm64 PCs get the native Arm64 build; every other PC gets x64. solidbreak keeps the two in separate compressed
; blocks, so an x64 PC never has to unpack the Arm64 files (and vice versa).
Source: "{#X64Dir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: not IsArm64
Source: "{#Arm64Dir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs solidbreak; Check: IsArm64
; Identity package for app notifications: registered in [Code] (notifications task), unregistered by [UninstallRun].
Source: "{#IdentityDir}\DynamicNotch-Identity.msix"; DestDir: "{app}\identity"; Flags: ignoreversion solidbreak
Source: "{#IdentityDir}\DynamicNotch-Identity.cer"; DestDir: "{app}\identity"; Flags: ignoreversion
Source: "identity.ps1"; DestDir: "{app}\identity"; Flags: ignoreversion

[Icons]
; Same name as the shortcut the portable build creates for itself (StartMenuService), so there is never a duplicate.
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "DynamicNotch"; \
    ValueData: """{app}\{#AppExe}"""; Tasks: startup

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[UninstallRun]
; Takes the notch's Claude Code hooks out of ~/.claude/settings.json, so none is left pointing at the deleted exe.
Filename: "{app}\{#AppExe}"; Parameters: "--claude-hooks-uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveClaudeHooks"
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; \
    Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\identity\identity.ps1"" -Unregister"; \
    Flags: runhidden waituntilterminated; RunOnceId: "UnregisterIdentity"

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  { Must match FirewallRule.RuleName in the app. }
  FirewallRuleName = 'Dynamic Notch (Notch Link)';

{ One notch per session: stop any running copy so its files can be replaced and the new one can start. }
procedure StopApp();
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if Code = 0 then Sleep(800);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopApp();
  Result := '';
end;

{ Runs identity.ps1 as the signed-in user (the package is registered per user); it asks for UAC itself only when the
  certificate isn't trusted yet. A failure never fails the setup: the app just runs without app notifications. }
procedure RegisterIdentity();
var
  Dir, Params: String;
  Code: Integer;
begin
  Dir := ExpandConstant('{app}\identity');
  Params := '-NoProfile -ExecutionPolicy Bypass -File "' + Dir + '\identity.ps1" -Register' +
    ' -AppDir "' + ExpandConstant('{app}') + '"' +
    ' -Msix "' + Dir + '\DynamicNotch-Identity.msix"' +
    ' -Cer "' + Dir + '\DynamicNotch-Identity.cer"';
  WizardForm.StatusLabel.Caption := 'Turning on app notifications...';
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, Code)
    or (Code <> 0) then
    Log('App notification setup failed (exit code ' + IntToStr(Code) + '), see %TEMP%\DynamicNotch-identity.log');
end;

{ Notch Link firewall rule: replaces any inbound rules for the installed exe (including block rules left by a cancelled
  Windows "allow access?" prompt, which would beat an allow rule) with one allow rule for TCP 52525 on Private and
  Domain networks. Runs elevated (one UAC prompt). A failure or a "No" never fails the setup. }
procedure AddFirewallRule();
var
  Exe, Params: String;
  Code: Integer;
begin
  Exe := ExpandConstant('{app}\{#AppExe}');
  Params := '/c netsh advfirewall firewall delete rule name=all dir=in program="' + Exe + '" >nul 2>&1 & ' +
    'netsh advfirewall firewall delete rule name="' + FirewallRuleName + '" program="' + Exe + '" >nul 2>&1 & ' +
    'netsh advfirewall firewall add rule name="' + FirewallRuleName + '" dir=in action=allow protocol=TCP localport=52525' +
    ' program="' + Exe + '" profile=private,domain enable=yes description="Lets your paired phone connect to Dynamic Notch (Notch Link)."';
  WizardForm.StatusLabel.Caption := 'Allowing Notch Link through Windows Firewall...';
  if not ShellExec('runas', ExpandConstant('{cmd}'), Params, '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    Log('Notch Link firewall rule not added (code ' + IntToStr(Code) + '); the app can add it from Settings > Notch Link');
end;

{ Removes the rule for this install, if there is one (asks for UAC only then). }
procedure RemoveFirewallRule();
var
  Exe: String;
  Code: Integer;
begin
  Exe := ExpandConstant('{app}\{#AppExe}');
  { "show rule" works without admin rights and exits with 0 only when a rule with that name exists. }
  if Exec(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall show rule name="' + FirewallRuleName + '"', '',
      SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
    ShellExec('runas', ExpandConstant('{sys}\netsh.exe'),
      'advfirewall firewall delete rule name="' + FirewallRuleName + '" program="' + Exe + '"', '',
      SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('notifications') then
    RegisterIdentity();
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('notchlink') then
    AddFirewallRule();
end;

function InitializeUninstall(): Boolean;
begin
  StopApp();
  Result := True;
end;

{ The app's own Start with Windows toggle may have written the Run value too: remove it when it points here. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usUninstall then
    RemoveFirewallRule();
  if CurUninstallStep = usPostUninstall then
    if RegQueryStringValue(HKCU, RunKey, 'DynamicNotch', Value) then
      if Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Value)) > 0 then
        RegDeleteValue(HKCU, RunKey, 'DynamicNotch');
end;
