; Auris Setup — src/Auris.Setup/CLAUDE.md. One script, two installers:
;   full  (Light=0): Service, Nexus and the prerequisite installers embedded; works offline.
;   light (Light=1): downloads Service and Nexus from this version's GitHub release, prerequisites from Microsoft.
; Built by tools/release/build-release.ps1, which passes every define below; not meant to be compiled by hand
; without them.

#ifndef AppVersion
  #error AppVersion is required (ISCC /DAppVersion=0.1.0-beta.1) — tools/release passes it from Directory.Build.props
#endif
#ifndef NumericVersion
  #error NumericVersion is required (ISCC /DNumericVersion=0.1.0.0)
#endif
#ifndef StringContract
  #error StringContract is required (ISCC /DStringContract=1) — the Nexus string contract language packs must match (docs/setup/10.1-language-packs.md §10.1)
#endif
#ifndef StateSchemaMajor
  #error StateSchemaMajor is required (ISCC /DStateSchemaMajor=3) — the state.json major this Auris Service reads, from PersistenceManager.cs (migrate-state.ps1)
#endif
#ifndef Light
  #define Light "0"
#endif
#ifndef Repo
  #define Repo "JHack93/Auris"
#endif
; The GitHub App used for the browser sign-in (docs/setup/07-light-installer.md §7 step 3). Public by design; empty disables that option.
#ifndef GitHubClientId
  #define GitHubClientId ""
#endif

#define Tag "v" + AppVersion
; Which release variant this installer carries (docs/setup/02-versioning.md §2): "1" the Dev-Release, "0" the normal
; release. Only names change; both share one AppId, so a PC has one Auris and installing the other variant switches it.
#ifndef Dev
  #define Dev "1"
#endif
#if Dev == "1"
  #define DevSuffix "-dev"
  #define DevLabel " (Dev)"
#else
  #define DevSuffix ""
  #define DevLabel ""
#endif
#define ServiceZip "Auris.Service-" + AppVersion + DevSuffix + ".zip"
#define NexusZip "Auris.Nexus-" + AppVersion + DevSuffix + ".zip"
; Optional packages (docs/setup/10.1-language-packs.md §10.1): the rolling release that holds them, and where language packs go under {app}\Nexus.
#define PackagesTag "packages"
#define LanguagePacksDir "Packages\Languages"
; Which installer this is, recorded in the uninstall entry so Auris Nexus updates with the same variant, and the name
; of the copy kept for Modify (docs/setup/11-implementation.md §11, package cache).
#if Light == "1"
  #define Variant "light"
#else
  #define Variant "full"
#endif
#define CachedSetup "Auris-Setup.exe"

#if Light == "1"
  #ifndef ServiceSha256
    #error ServiceSha256 is required for the light installer
  #endif
  #ifndef NexusSha256
    #error NexusSha256 is required for the light installer
  #endif
  #define OutputName "Auris-Setup-Light-" + AppVersion + DevSuffix
#else
  #ifndef PayloadDir
    #error PayloadDir is required for the full installer (Service\, Nexus\, prereqs\)
  #endif
  #define OutputName "Auris-Setup-" + AppVersion + DevSuffix
#endif

[Setup]
; Shared by the normal and Dev variants (user, 2026-10-08): one installation per PC, never side by side.
AppId={{6BC613DE-019E-49FC-90D0-C7D5985211C3}
AppName=Auris
AppVersion={#AppVersion}
AppVerName=Auris {#AppVersion}{#DevLabel}
AppPublisher=jhack93
AppPublisherURL=https://github.com/{#Repo}
VersionInfoVersion={#NumericVersion}
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={autopf}\Auris
; Always available; the maintenance page (Repair / Change / Uninstall) decides whether it is shown.
DisableDirPage=no
; Start menu folder, asked like the install folder; AllowNoIcons adds "Don't create a Start Menu folder".
DefaultGroupName=Auris
DisableProgramGroupPage=no
AllowNoIcons=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 2004: Auris Nexus targets the 10.0.19041 Windows SDK (its WPF BlazorWebView needs the SDK projection,
; docs/nexus/02-stack.md §2); WebView2 and .NET 10 reach further back, so Nexus is the limit.
MinVersion=10.0.19041
WizardStyle=modern
; The installer's own icon: the Auris logo, the same .ico built into Auris.Nexus.exe (tools/icon-gen/gen_app_icon.py).
SetupIconFile=..\..\assets\brand\auris.ico
OutputDir=output
OutputBaseFilename={#OutputName}
Compression=lzma2/max
SolidCompression=yes
UninstallDisplayName=Auris {#AppVersion}{#DevLabel}
UninstallDisplayIcon={app}\Nexus\Auris.Nexus.exe
; Nexus is closed by hand in PrepareToInstall (the light variant's files are not in [Files], so the Restart
; Manager would not know about them); the service is stopped by provision.ps1.
CloseApplications=no
; Always a log in %TEMP% ("Setup Log <date> #NNN.txt"), so a failed or odd install can be diagnosed afterwards.
SetupLogging=yes

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; A clean slate on upgrade: a file dropped between versions must not linger. Service is already stopped
; (PrepareToInstall runs before this).
Type: filesandordirs; Name: "{app}\Service"
Type: filesandordirs; Name: "{app}\Nexus"
; Up to 0.1.0-beta.2 the shortcut sat loose in the Start menu; it now lives in the Start menu folder.
Type: files; Name: "{autoprograms}\Auris Nexus.lnk"

[Files]
Source: "provision.ps1"; DestDir: "{app}\Setup"; Flags: ignoreversion
Source: "install-packages.ps1"; Flags: dontcopy
Source: "migrate-state.ps1"; Flags: dontcopy
#if Light == "1"
Source: "github-download.ps1"; Flags: dontcopy
Source: "language-packs.ps1"; Flags: dontcopy
#else
; Language packs picked at release-build time (docs/setup/10.1-language-packs.md §10.1): the list, and each pack's zip.
Source: "{#PayloadDir}\packages\packs.tsv"; Flags: dontcopy
Source: "{#PayloadDir}\packages\*.zip"; Flags: dontcopy skipifsourcedoesntexist
Source: "{#PayloadDir}\Service\*"; DestDir: "{app}\Service"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\Nexus\*"; DestDir: "{app}\Nexus"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\prereqs\windowsdesktop-runtime-win-x64.exe"; Flags: dontcopy
Source: "{#PayloadDir}\prereqs\MicrosoftEdgeWebview2Setup.exe"; Flags: dontcopy
#endif

[UninstallDelete]
; The light variant extracts these outside [Files], so the uninstaller has no record of them.
Type: filesandordirs; Name: "{app}\Service"
Type: filesandordirs; Name: "{app}\Nexus"
; The cached installer is copied by code, not [Files].
Type: filesandordirs; Name: "{app}\Setup"

[Icons]
Name: "{group}\Auris Nexus"; Filename: "{app}\Nexus\Auris.Nexus.exe"
Name: "{group}\Modify Auris"; Filename: "{app}\Setup\{#CachedSetup}"
Name: "{group}\{cm:UninstallProgram,Auris}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Auris Nexus"; Filename: "{app}\Nexus\Auris.Nexus.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Nexus\Auris.Nexus.exe"; Description: "{cm:LaunchProgram,Auris Nexus}"; Flags: postinstall nowait skipifsilent runasoriginaluser; Check: not IsQuick

[Code]
const
  BM_CLICK = $00F5;
  NexusExe = 'Auris.Nexus.exe';
  ProvisionScript = 'provision.ps1';
  DotNetInstaller = 'windowsdesktop-runtime-win-x64.exe';
  WebView2Installer = 'MicrosoftEdgeWebview2Setup.exe';
  WebView2ClientKey = 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

  { Inno's own uninstall entry for this AppId — the one record of an existing installation and its version. }
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6BC613DE-019E-49FC-90D0-C7D5985211C3}_is1';
  MaintenanceRepair = 0;
  MaintenanceChange = 1;
  MaintenanceUninstall = 2;

var
  MaintenancePage: TInputOptionWizardPage;
  { InstalledDir, not WizardForm.PrevAppDir: on a fresh machine PrevAppDir was observed to hold a default-looking
    path (C:\Program Files\Auris) with nothing installed, and the old-folder cleanup trusted it. }
  InstalledVersion, InstalledUninstaller, InstalledDir: String;
  ClosingForUninstall: Boolean;
  UserModePage: TInputOptionWizardPage;
  NeedDotNet, NeedWebView2: Boolean;
  UninstallDeleteData: Boolean;
  { /QUICK (docs/setup/11-implementation.md §11): Auris Nexus's one-click update — an upgrade that asks nothing, unless GitHub access does. }
  QuickMode: Boolean;
  { Clean install: offered when saved data exists, off by default; the data goes before provisioning recreates it. }
  CleanPage: TInputOptionWizardPage;
  { Language packs (docs/setup/10.1-language-packs.md §10.1): the page, what can be installed (parallel arrays, one entry per language), and the
    languages the existing installation has, as ";it;fr;". }
  LanguagePage: TInputOptionWizardPage;
  PackCultures, PackAssets, PackHashes: TArrayOfString;
  PacksLoaded: Boolean;
  PreviousLanguages: String;
#if Light == "1"
  AccessPage: TInputQueryWizardPage;
  AccessStatusLabel: TNewStaticText;
  AccessChecked, AccessGranted: Boolean;
  GitHubToken: String;
  MicrosoftDownloadPage: TDownloadWizardPage;
  GitHubDownloadPage: TOutputMarqueeProgressWizardPage;
  PackListPage: TOutputMarqueeProgressWizardPage;

function GetTickCount: DWORD;
  external 'GetTickCount@kernel32.dll stdcall';
#endif

function LCIDToLocaleName(Locale: DWORD; lpName: String; cchName: Integer; dwFlags: DWORD): Integer;
  external 'LCIDToLocaleName@kernel32.dll stdcall';
function SetEnvironmentVariable(lpName, lpValue: String): BOOL;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall';

{ ---------- helpers ---------- }

function PowerShellExe: String;
begin
  Result := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
end;

{ Setup started from a PowerShell 7 prompt inherits its PSModulePath, and the Windows PowerShell it runs then
  autoloads PowerShell 7's copies of the built-in modules and fails ("Get-Acl ... could not be loaded"). Every
  script here uses built-in modules only, so Windows PowerShell's own folders are all it needs. Called once, at
  startup, by Setup and by the uninstaller; children inherit it. }
procedure UseWindowsPowerShellModulePath;
begin
  SetEnvironmentVariable('PSModulePath', ExpandConstant('{commonpf64}\WindowsPowerShell\Modules;{sys}\WindowsPowerShell\v1.0\Modules'));
end;

{ Runs a PowerShell script hidden, logging its output; True on exit code 0. ErrorText gets stderr, or stdout
  when stderr is empty, so a failure can be shown to the user as-is. }
function RunPowerShell(const Arguments: String; var ErrorText: String): Boolean;
var
  ResultCode, I: Integer;
  Output: TExecOutput;
begin
  ErrorText := '';
  Log('powershell ' + Arguments);
  Result := ExecAndCaptureOutput(PowerShellExe, '-NoProfile -NonInteractive -ExecutionPolicy Bypass ' + Arguments,
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode, Output) and (ResultCode = 0);
  for I := 0 to GetArrayLength(Output.StdOut) - 1 do Log('  ' + Output.StdOut[I]);
  for I := 0 to GetArrayLength(Output.StdErr) - 1 do
  begin
    Log('  ! ' + Output.StdErr[I]);
    ErrorText := ErrorText + Output.StdErr[I] + #13#10;
  end;
  if (not Result) and (ErrorText = '') then
    for I := 0 to GetArrayLength(Output.StdOut) - 1 do ErrorText := ErrorText + Output.StdOut[I] + #13#10;
end;

function RunProvision(const Arguments: String; var ErrorText: String): Boolean;
begin
  Result := RunPowerShell('-File "' + ExpandConstant('{tmp}\') + ProvisionScript + '" ' + Arguments, ErrorText);
end;

function ExtractZip(const Zip, Destination: String; var ErrorText: String): Boolean;
begin
  Result := RunPowerShell('-Command "Expand-Archive -LiteralPath ''' + Zip + ''' -DestinationPath ''' + Destination + ''' -Force"', ErrorText);
end;

{ Graceful first (WM_CLOSE lets Nexus save its window state), forced only if it is still there. }
procedure CloseNexus;
var
  ResultCode: Integer;
begin
  if Exec('taskkill.exe', '/IM ' + NexusExe, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
  begin
    Sleep(2000);
    Exec('taskkill.exe', '/F /IM ' + NexusExe, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

{ A bare command-line switch such as /QUICK; the param constant only reads /NAME=value. }
function HasSwitch(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/' + Name) = 0 then Result := True;
end;

function IsQuick: Boolean;
begin
  Result := QuickMode;
end;

function DataDir: String;
begin
  Result := ExpandConstant('{commonappdata}\Auris');
end;

{ Deletes a folder, retrying for a few seconds: Nexus was only just closed, and it or its WebView2 helpers can hold
  files open a moment longer — found 2026-10-04, when a single attempt deleted nothing at all, because DelTree gives up
  at the first file it cannot remove. Logs the outcome; True when the folder is gone. }
function DeleteFolderPatiently(const Folder: String): Boolean;
var
  Attempt: Integer;
begin
  Result := not DirExists(Folder);
  Attempt := 0;
  while not Result and (Attempt < 10) do
  begin
    if Attempt > 0 then Sleep(1000);
    DelTree(Folder, True, True, True);
    Result := not DirExists(Folder);
    Attempt := Attempt + 1;
  end;
  if Result then
    Log('Deleted ' + Folder + ' (attempts: ' + IntToStr(Attempt) + ')')
  else
    Log('Could not delete ' + Folder + ' after ' + IntToStr(Attempt) + ' attempts');
end;

{ ---------- prerequisites (docs/setup/06-prerequisites.md §6) ---------- }

{ Service needs Microsoft.NETCore.App 10.x; Nexus (a WPF app since 2026-09-24) also needs
  Microsoft.WindowsDesktop.App 10.x — both read from the published runtimeconfig.json files. The Windows Desktop
  Runtime installer carries the base runtime too, so one installer covers both, and both frameworks must be
  present for the check to pass. The installer records itself under the 32-bit registry view even on x64; the
  folder check covers a manual/xcopy install. }
function IsSharedFramework10Installed(const Name: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  FindRec: TFindRec;
begin
  Result := False;
  if RegGetValueNames(HKLM32, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\' + Name, Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if Copy(Names[I], 1, 3) = '10.' then Result := True;
  if not Result then
    if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\' + Name + '\10.*'), FindRec) then
    begin
      Result := True;
      FindClose(FindRec);
    end;
end;

function IsDotNet10Installed: Boolean;
begin
  Result := IsSharedFramework10Installed('Microsoft.NETCore.App')
    and IsSharedFramework10Installed('Microsoft.WindowsDesktop.App');
end;

function IsValidWebView2Version(const Root: Integer; const Key: String): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(Root, Key, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0');
end;

function IsWebView2Installed: Boolean;
begin
  Result := IsValidWebView2Version(HKLM32, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}')
    or IsValidWebView2Version(HKCU, WebView2ClientKey);
end;

{ 3010 = success, reboot requested; 1638 = a newer version is already there. Neither is a failure here. }
function RunPrerequisite(const Path, Params, Name: String): String;
var
  ResultCode: Integer;
begin
  Result := '';
  Log('Installing ' + Name + ': ' + Path + ' ' + Params);
  if not Exec(Path, Params, '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
    Result := Name + ' installer could not be started: ' + SysErrorMessage(ResultCode)
  else if (ResultCode <> 0) and (ResultCode <> 3010) and (ResultCode <> 1638) then
    Result := Name + ' installer failed with exit code ' + IntToStr(ResultCode) + '.';
end;

{ ---------- single-user / multi-user (docs/setup/05-install-steps.md §5 step 7) ---------- }

{ On upgrade, the previous answer is the default. Spaces are stripped so both Service's writer and
  PowerShell's ConvertTo-Json (which pads after the colon) are recognised. }
function PreviouslyMultiUser: Boolean;
var
  Content: AnsiString;
  Text: String;
begin
  Result := False;
  if LoadStringFromFile(ExpandConstant('{commonappdata}\Auris\settings.json'), Content) then
  begin
    Text := String(Content);
    StringChangeEx(Text, ' ', '', True);
    Result := Pos('"requireActiveConsoleSession":false', Text) > 0;
  end;
end;

{ ---------- GitHub access, light installer only (docs/setup/07-light-installer.md §7) ---------- }
#if Light == "1"

function ReleaseApiUrl: String;
begin
  Result := 'https://api.github.com/repos/{#Repo}/releases/tags/{#Tag}';
end;

function HttpRequest(const Method, Url, Body, Accept, Token: String; var Status: Integer; var Response: String): Boolean;
var
  Request: Variant;
begin
  Result := False;
  Status := 0;
  Response := '';
  try
    Request := CreateOleObject('WinHttp.WinHttpRequest.5.1');
    Request.Open(Method, Url, False);
    Request.SetRequestHeader('User-Agent', 'Auris-Setup');
    if Accept <> '' then Request.SetRequestHeader('Accept', Accept);
    if Token <> '' then Request.SetRequestHeader('Authorization', 'Bearer ' + Token);
    if Body <> '' then Request.SetRequestHeader('Content-Type', 'application/x-www-form-urlencoded');
    Request.Send(Body);
    Status := Request.Status;
    Response := Request.ResponseText;
    Result := True;
  except
    Log(Method + ' ' + Url + ' failed: ' + GetExceptionMessage);
  end;
end;

function CanReadRelease(const Token: String): Boolean;
var
  Status: Integer;
  Response: String;
begin
  Result := HttpRequest('GET', ReleaseApiUrl, '', 'application/vnd.github+json', Token, Status, Response) and (Status = 200);
  { Never log the token itself — only whether one was used. }
  if Token = '' then
    Log('Release access, anonymous: HTTP ' + IntToStr(Status))
  else
    Log('Release access, with token: HTTP ' + IntToStr(Status));
end;

{ GitHub's login endpoints answer form-encoded unless asked for JSON, which keeps this parser trivial. }
function FormValue(const Form, Key: String): String;
var
  Rest, Pair: String;
  P: Integer;
begin
  Result := '';
  Rest := Form + '&';
  while Rest <> '' do
  begin
    P := Pos('&', Rest);
    Pair := Copy(Rest, 1, P - 1);
    Delete(Rest, 1, P);
    if Copy(Pair, 1, Length(Key) + 1) = Key + '=' then
    begin
      Result := Copy(Pair, Length(Key) + 2, MaxInt);
      Exit;
    end;
  end;
end;

function TryGhToken: String;
var
  ResultCode: Integer;
  Output: TExecOutput;
begin
  Result := '';
  if ExecAndCaptureOutput('gh.exe', 'auth token', '', SW_HIDE, ewWaitUntilTerminated, ResultCode, Output)
     and (ResultCode = 0) and (GetArrayLength(Output.StdOut) > 0) then
    Result := Trim(Output.StdOut[0]);
end;

{ GitHub device flow (docs/setup/07-light-installer.md §7 step 3). The waiting loop is the flow itself — GitHub offers no push for "the user
  approved" — and it is bounded by the code's own expiry. }
function DeviceFlowLogin: String;
var
  Status, Interval, ExpiresIn, ErrorCode: Integer;
  Response, DeviceCode, UserCode, Error: String;
  Deadline, NextPoll: DWORD;
  Progress: TOutputProgressWizardPage;
begin
  Result := '';
  if not HttpRequest('POST', 'https://github.com/login/device/code', 'client_id={#GitHubClientId}', '', '', Status, Response)
     or (Status <> 200) then
  begin
    MsgBox('Could not start the GitHub sign-in (HTTP ' + IntToStr(Status) + ').', mbError, MB_OK);
    Exit;
  end;
  DeviceCode := FormValue(Response, 'device_code');
  UserCode := FormValue(Response, 'user_code');
  Interval := StrToIntDef(FormValue(Response, 'interval'), 5);
  ExpiresIn := StrToIntDef(FormValue(Response, 'expires_in'), 900);

  MsgBox('Your browser will open GitHub''s device sign-in page.' + #13#10#13#10 +
    'Enter this code there:    ' + UserCode + #13#10#13#10 +
    'Then approve Auris Setup. This window continues on its own once you have.', mbInformation, MB_OK);
  ShellExec('open', 'https://github.com/login/device', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);

  Progress := CreateOutputProgressPage('Signing in to GitHub', 'Waiting for you to approve code ' + UserCode + ' in the browser...');
  Progress.Show;
  try
    Deadline := GetTickCount + DWORD(ExpiresIn) * 1000;
    NextPoll := GetTickCount + DWORD(Interval) * 1000;
    while GetTickCount < Deadline do
    begin
      Progress.SetProgress(0, 0);
      Sleep(200);
      if GetTickCount < NextPoll then Continue;
      if HttpRequest('POST', 'https://github.com/login/oauth/access_token',
           'client_id={#GitHubClientId}&device_code=' + DeviceCode + '&grant_type=urn:ietf:params:oauth:grant-type:device_code',
           '', '', Status, Response) then
      begin
        Result := FormValue(Response, 'access_token');
        if Result <> '' then Exit;
        Error := FormValue(Response, 'error');
        if Error = 'slow_down' then
          Interval := Interval + 5
        else if Error <> 'authorization_pending' then
        begin
          MsgBox('GitHub sign-in ended: ' + Error + '.', mbError, MB_OK);
          Exit;
        end;
      end;
      NextPoll := GetTickCount + DWORD(Interval) * 1000;
    end;
    MsgBox('The sign-in code expired before it was approved.', mbError, MB_OK);
  finally
    Progress.Hide;
  end;
end;

procedure SignInButtonClick(Sender: TObject);
var
  Token: String;
begin
  Token := DeviceFlowLogin;
  if (Token <> '') and CanReadRelease(Token) then
  begin
    GitHubToken := Token;
    AccessGranted := True;
    AccessStatusLabel.Caption := 'Signed in. Click Next to continue.';
  end
  else if Token <> '' then
    AccessStatusLabel.Caption := 'Signed in, but that account cannot read {#Repo}.';
end;

{ Anonymous first (a public repo never shows this page), then the gh CLI's own login. }
procedure CheckAutomaticAccess;
var
  Token: String;
begin
  if AccessChecked then Exit;
  AccessChecked := True;
  if CanReadRelease('') then
  begin
    AccessGranted := True;
    Exit;
  end;
  Token := TryGhToken;
  if (Token <> '') and CanReadRelease(Token) then
  begin
    GitHubToken := Token;
    AccessGranted := True;
  end;
end;

{ Assets is a comma-separated list; github-download.ps1 splits it itself. }
function DownloadAssets(const Tag, Assets: String; var ErrorText: String): Boolean;
begin
  ExtractTemporaryFile('github-download.ps1');
  { Inherited by the child process only; cleared straight after. }
  SetEnvironmentVariable('AURIS_GH_TOKEN', GitHubToken);
  try
    Result := RunPowerShell('-File "' + ExpandConstant('{tmp}\github-download.ps1') + '" -Repo "{#Repo}" -Tag "' + Tag + '"' +
      ' -OutDir "' + ExpandConstant('{tmp}') + '" -Assets "' + Assets + '"', ErrorText);
  finally
    SetEnvironmentVariable('AURIS_GH_TOKEN', '');
  end;
end;

function DownloadFromGitHub(var ErrorText: String): Boolean;
begin
  Result := DownloadAssets('{#Tag}', '{#ServiceZip},{#NexusZip}', ErrorText);
  if not Result then Exit;

  if GetSHA256OfFile(ExpandConstant('{tmp}\{#ServiceZip}')) <> LowerCase('{#ServiceSha256}') then
    ErrorText := '{#ServiceZip} does not match the checksum this installer was built with.'
  else if GetSHA256OfFile(ExpandConstant('{tmp}\{#NexusZip}')) <> LowerCase('{#NexusSha256}') then
    ErrorText := '{#NexusZip} does not match the checksum this installer was built with.';
  Result := ErrorText = '';
end;
#endif

{ ---------- install folder ---------- }

function SamePath(const A, B: String): Boolean;
begin
  Result := CompareText(RemoveBackslashUnlessRoot(A), RemoveBackslashUnlessRoot(B)) = 0;
end;

function IsDirEmpty(const Dir: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := True;
  if FindFirst(AddBackslash(Dir) + '*', FindRec) then
  try
    repeat
      if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
      begin
        Result := False;
        Exit;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

{ provision.ps1 may restrict the install folder's permissions (docs/setup/05-install-steps.md §5), and upgrade wipes its Service\ and Nexus\,
  so the folder must be Auris's alone: a new or empty folder, or the previous Auris installation. }
function CheckInstallDir(const Dir: String): Boolean;
begin
  Result := True;
  { "D:" or "D:\" — a drive root is never Auris's alone. }
  if Length(RemoveBackslashUnlessRoot(Dir)) <= 3 then
  begin
    MsgBox('Auris cannot be installed directly in a drive''s root. Choose a folder, for example ' +
      AddBackslash(ExtractFileDrive(Dir)) + 'Auris.', mbError, MB_OK);
    Result := False;
  end
  else if DirExists(Dir) and not IsDirEmpty(Dir) and not SamePath(Dir, InstalledDir)
          and not FileExists(AddBackslash(Dir) + 'unins000.dat') then
  begin
    MsgBox('The folder' + #13#10 + Dir + #13#10 + 'already contains other files.' + #13#10#13#10 +
      'Auris needs a folder of its own, because Setup may restrict who can write to it. ' +
      'Choose an empty or new folder.', mbError, MB_OK);
    Result := False;
  end;
end;

{ After an upgrade into a different folder: the service and shortcuts now point at the new one, so the old
  copy is dead weight. Only what Auris Setup puts there is removed; the folder itself only if that empties it. }
procedure RemovePreviousInstallDir;
var
  Previous: String;
begin
  Previous := InstalledDir;
  if (Previous = '') or SamePath(Previous, ExpandConstant('{app}')) or not DirExists(Previous) then Exit;
  Log('Removing previous installation folder ' + Previous);
  DelTree(AddBackslash(Previous) + 'Service', True, True, True);
  DelTree(AddBackslash(Previous) + 'Nexus', True, True, True);
  DelTree(AddBackslash(Previous) + 'Setup', True, True, True);
  DelTree(AddBackslash(Previous) + 'unins*.*', False, True, False);
  RemoveDir(Previous);
end;

{ ---------- maintenance: Repair / Change / Uninstall ---------- }

function NextIdentifier(var Rest: String): String;
var
  P: Integer;
begin
  P := Pos('.', Rest);
  if P = 0 then
  begin
    Result := Rest;
    Rest := '';
  end
  else
  begin
    Result := Copy(Rest, 1, P - 1);
    Delete(Rest, 1, P);
  end;
end;

function IsNumeric(const S: String): Boolean;
var
  I: Integer;
begin
  Result := S <> '';
  for I := 1 to Length(S) do
    if (S[I] < '0') or (S[I] > '9') then Result := False;
end;

function Sign(const Value: Integer): Integer;
begin
  if Value < 0 then Result := -1 else if Value > 0 then Result := 1 else Result := 0;
end;

{ SemVer 2.0 precedence (docs/setup/02-versioning.md §2): core numerically; a release outranks any pre-release of it; pre-release
  identifiers compared one by one, numeric ones numerically and below alphanumeric ones, and a shorter
  list below a longer one it prefixes. Build metadata (+...) is ignored. }
function CompareSemVer(A, B: String): Integer;
var
  PreA, PreB, X, Y: String;
  I, P: Integer;
begin
  P := Pos('+', A); if P > 0 then A := Copy(A, 1, P - 1);
  P := Pos('+', B); if P > 0 then B := Copy(B, 1, P - 1);
  PreA := ''; P := Pos('-', A); if P > 0 then begin PreA := Copy(A, P + 1, MaxInt); A := Copy(A, 1, P - 1); end;
  PreB := ''; P := Pos('-', B); if P > 0 then begin PreB := Copy(B, P + 1, MaxInt); B := Copy(B, 1, P - 1); end;

  for I := 1 to 3 do
  begin
    Result := Sign(StrToIntDef(NextIdentifier(A), 0) - StrToIntDef(NextIdentifier(B), 0));
    if Result <> 0 then Exit;
  end;

  if (PreA = '') and (PreB = '') then begin Result := 0; Exit; end;
  if PreA = '' then begin Result := 1; Exit; end;
  if PreB = '' then begin Result := -1; Exit; end;

  while True do
  begin
    if (PreA = '') and (PreB = '') then begin Result := 0; Exit; end;
    if PreA = '' then begin Result := -1; Exit; end;
    if PreB = '' then begin Result := 1; Exit; end;
    X := NextIdentifier(PreA);
    Y := NextIdentifier(PreB);
    if IsNumeric(X) and IsNumeric(Y) then
      Result := Sign(StrToIntDef(X, 0) - StrToIntDef(Y, 0))
    else if IsNumeric(X) then
      Result := -1
    else if IsNumeric(Y) then
      Result := 1
    else
      Result := Sign(CompareStr(X, Y));
    if Result <> 0 then Exit;
  end;
end;

function IsInstalled: Boolean;
begin
  Result := InstalledVersion <> '';
end;

function IsRepair: Boolean;
begin
  { Nested, not "and": MaintenancePage exists only when something is installed. }
  Result := False;
  if IsInstalled then Result := MaintenancePage.SelectedValueIndex = MaintenanceRepair;
end;

procedure CreateMaintenancePage;
var
  Order: Integer;
begin
  Order := CompareSemVer('{#AppVersion}', InstalledVersion);
  MaintenancePage := CreateInputOptionPage(wpWelcome,
    'Auris is already installed', 'Version ' + InstalledVersion + ' is installed in ' + InstalledDir + '.',
    'What do you want to do?', True, False);
  if Order = 0 then
    MaintenancePage.Add('Repair: reinstall version ' + InstalledVersion + ' in the same folder, keeping all settings')
  else if Order > 0 then
    MaintenancePage.Add('Upgrade from ' + InstalledVersion + ' to {#AppVersion}, in the same folder, keeping all settings')
  else
    MaintenancePage.Add('Downgrade from ' + InstalledVersion + ' to the OLDER {#AppVersion}, in the same folder, keeping all settings');
  MaintenancePage.Add('Change: choose a different folder, or who may use Auris on this PC');
  MaintenancePage.Add('Uninstall Auris ' + InstalledVersion);
  MaintenancePage.SelectedValueIndex := MaintenanceRepair;
end;

{ Returns False to stay on the page. }
function MaintenanceNext: Boolean;
var
  ResultCode: Integer;
begin
  Result := True;
  if MaintenancePage.SelectedValueIndex = MaintenanceUninstall then
  begin
    { The uninstaller relaunches itself from a temporary copy, so there is nothing to wait for; Setup closes. }
    if not Exec(InstalledUninstaller, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode) then
    begin
      MsgBox('Could not start the uninstaller (' + InstalledUninstaller + '): ' + SysErrorMessage(ResultCode) + '.' + #13#10 +
        'Use Settings > Apps instead.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
    ClosingForUninstall := True;
    WizardForm.Close;
    Result := False;
    Exit;
  end;

  if CompareSemVer('{#AppVersion}', InstalledVersion) < 0 then
    Result := MsgBox('Version ' + InstalledVersion + ' is newer than this installer''s {#AppVersion}.' + #13#10#13#10 +
      'Downgrading keeps your data, but the older version may not understand settings or state the newer one wrote. ' +
      'Continue?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if ClosingForUninstall then Confirm := False;
end;

{ ---------- language packs (docs/setup/10.1-language-packs.md §10.1) ---------- }

procedure AddPreviousLanguagesIn(const Folder: String);
var
  FindRec: TFindRec;
begin
  if FindFirst(Folder + '\*', FindRec) then
  try
    repeat
      if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and (FindRec.Name <> '.') and (FindRec.Name <> '..')
         and (Pos(';' + Lowercase(FindRec.Name) + ';', PreviousLanguages) = 0) then
        PreviousLanguages := PreviousLanguages + Lowercase(FindRec.Name) + ';';
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

{ The languages the installed Nexus has, before this run's upgrade wipes its folder: in Packages\Languages, or in
  Languages for a Nexus up to 0.6.0, from before packages had a folder of their own. }
procedure ReadPreviousLanguages;
begin
  PreviousLanguages := ';';
  if InstalledDir = '' then Exit;
  AddPreviousLanguagesIn(InstalledDir + '\Nexus\{#LanguagePacksDir}');
  AddPreviousLanguagesIn(InstalledDir + '\Nexus\Languages');
  Log('Installed language packs: ' + PreviousLanguages);
end;

{ culture <TAB> nativeName <TAB> version <TAB> asset <TAB> sha256 — written by language-packs.ps1. }
procedure ParsePackList(const Path: String);
var
  Lines, Fields: TStringList;
  I, N: Integer;
  Culture: String;
begin
  if not FileExists(Path) then Exit;
  Lines := TStringList.Create;
  Fields := TStringList.Create;
  try
    { The file carries a UTF-8 BOM, which is what makes LoadFromFile read it as UTF-8. }
    Lines.LoadFromFile(Path);
    Fields.Delimiter := #9;
    Fields.StrictDelimiter := True;
    for I := 0 to Lines.Count - 1 do
    begin
      if Trim(Lines[I]) = '' then Continue;
      Fields.DelimitedText := Lines[I];
      if Fields.Count < 5 then Continue;
      Culture := Lowercase(Fields[0]);
      N := GetArrayLength(PackCultures);
      SetArrayLength(PackCultures, N + 1);
      SetArrayLength(PackAssets, N + 1);
      SetArrayLength(PackHashes, N + 1);
      PackCultures[N] := Culture;
      PackAssets[N] := Fields[3];
      PackHashes[N] := Lowercase(Fields[4]);
      if Culture = 'en' then
      begin
        { English is built into Nexus; its pack carries the newest English text, and is always installed. }
        LanguagePage.Add(Fields[1] + ' (' + Culture + ') - always installed');
        LanguagePage.Values[N] := True;
        LanguagePage.CheckListBox.ItemEnabled[N] := False;
      end
      else
      begin
        LanguagePage.Add(Fields[1] + ' (' + Culture + ')');
        LanguagePage.Values[N] := Pos(';' + Culture + ';', PreviousLanguages) > 0;
      end;
    end;
  finally
    Fields.Free;
    Lines.Free;
  end;
end;

{ Windows' display language as a culture name ('it-it'), or '' if Windows cannot name it. }
function DisplayCulture: String;
var
  Name: String;
  Count: Integer;
begin
  Name := StringOfChar(' ', 85); { LOCALE_NAME_MAX_LENGTH }
  Count := LCIDToLocaleName(GetUILanguage, Name, 85, 0);
  if Count > 1 then
    Result := Lowercase(Copy(Name, 1, Count - 1)) { the count includes the terminating null }
  else
    Result := '';
end;

{ A fresh install has no languages of its own to keep, so it ticks the pack for Windows' display language, walking
  up its parents (it-IT, then it) — otherwise a silent or clicked-through install on an Italian Windows ends English-only. }
procedure TickDisplayLanguage;
var
  Culture: String;
  I, Dash: Integer;
begin
  Culture := DisplayCulture;
  Log('Windows display language: ' + Culture);
  while Culture <> '' do
  begin
    for I := 0 to GetArrayLength(PackCultures) - 1 do
      if PackCultures[I] = Culture then
      begin
        LanguagePage.Values[I] := True;
        Log('Ticked language pack ' + Culture + ' for the display language');
        Exit;
      end;
    Dash := 0;
    for I := Length(Culture) downto 1 do
      if (Dash = 0) and (Culture[I] = '-') then Dash := I;
    if Dash = 0 then Exit;
    Culture := Copy(Culture, 1, Dash - 1);
  end;
end;

{ Once per run, when the language page is reached. Not being able to list packs never stops the install: Nexus
  then has English, which it always has. }
procedure LoadPacks;
var
  ErrorText: String;
#if Light == "1"
  Loaded: Boolean;
#endif
begin
  if PacksLoaded then Exit;
  PacksLoaded := True;
#if Light == "1"
  ExtractTemporaryFile('language-packs.ps1');
  { A page of its own while fetching: otherwise the previous page stays up, unresponsive, until GitHub answers. }
  PackListPage.Show;
  try
    PackListPage.Animate;
    Loaded := DownloadAssets('{#PackagesTag}', 'packages.json', ErrorText)
      and RunPowerShell('-File "' + ExpandConstant('{tmp}\language-packs.ps1') + '" -IndexPath "' +
        ExpandConstant('{tmp}\packages.json') + '" -Contract {#StringContract} -OutFile "' + ExpandConstant('{tmp}\packs.tsv') + '"', ErrorText);
  finally
    PackListPage.Hide;
  end;
  if not Loaded then
  begin
    Log('Language packs unavailable: ' + ErrorText);
    if not WizardSilent then
      MsgBox('Could not get the list of language packs, so Auris Nexus will be installed in English only.' + #13#10#13#10 +
        ErrorText, mbInformation, MB_OK);
    Exit;
  end;
#else
  ExtractTemporaryFile('packs.tsv');
#endif
  ParsePackList(ExpandConstant('{tmp}\packs.tsv'));
  if InstalledDir = '' then TickDisplayLanguage;
end;

function IsPackSelected(const I: Integer): Boolean;
begin
  Result := LanguagePage.Values[I] or (PackCultures[I] = 'en');
end;

{ The page is worth showing only when there is a language to choose: English alone is always installed. }
function HasOptionalPacks: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 0 to GetArrayLength(PackCultures) - 1 do
    if PackCultures[I] <> 'en' then Result := True;
end;

#if Light == "1"
{ Light: at the Ready page, with Auris itself. Checked against the index's SHA-256 — the installer cannot carry a
  pack's hash, since packs are published after it. }
function DownloadPacks(var ErrorText: String): Boolean;
var
  I: Integer;
  Assets: String;
begin
  Result := True;
  Assets := '';
  for I := 0 to GetArrayLength(PackCultures) - 1 do
    if IsPackSelected(I) then
    begin
      if Assets <> '' then Assets := Assets + ',';
      Assets := Assets + PackAssets[I];
    end;
  if Assets = '' then Exit;
  Result := DownloadAssets('{#PackagesTag}', Assets, ErrorText);
end;
#endif

{ After Nexus is in place: Setup wiped the app's Nexus folder, so every chosen pack is written afresh and an unticked one is
  simply not there any more. A pack that fails is reported and skipped; Nexus falls back to English for it. }
procedure InstallPacks;
var
  I: Integer;
  Zip, ErrorText, Failed: String;
begin
  Failed := '';
  for I := 0 to GetArrayLength(PackCultures) - 1 do
  begin
    if not IsPackSelected(I) then Continue;
#if Light != "1"
    ExtractTemporaryFile(PackAssets[I]);
#endif
    Zip := ExpandConstant('{tmp}\') + PackAssets[I];
    if GetSHA256OfFile(Zip) <> PackHashes[I] then
      Failed := Failed + PackAssets[I] + ': does not match the packages index' + #13#10
    else if not ExtractZip(Zip, ExpandConstant('{app}\Nexus\{#LanguagePacksDir}\') + PackCultures[I], ErrorText) then
      Failed := Failed + PackAssets[I] + ': ' + ErrorText + #13#10
    else
      Log('Installed language pack ' + PackAssets[I]);
  end;
  if (Failed <> '') and not WizardSilent then
    MsgBox('Some language packs could not be installed; Auris Nexus shows English instead:' + #13#10#13#10 + Failed, mbError, MB_OK);
end;

{ ---------- packages-only update (docs/setup/10.1-language-packs.md §10.1) ---------- }

{ /PACKAGES=<folder>: Auris Nexus downloaded packages.json and the packs it wants there; install-packages.ps1 checks
  everything in it and updates the installed packs, and Setup ends without touching anything else. Run by the copy
  of Setup kept in the installation's Setup folder, so its string contract is the installed Nexus's. Nexus reads the outcome from the
  packs on disk; this only logs (/LOG). }
procedure InstallPackagesOnly(const Source: String);
var
  Location, ErrorText: String;
begin
  if not RegQueryStringValue(HKLM64, UninstallKey, 'InstallLocation', Location) then
  begin
    Log('Packages update: Auris is not installed');
    Exit;
  end;
  ExtractTemporaryFile('install-packages.ps1');
  if RunPowerShell('-File "' + ExpandConstant('{tmp}\install-packages.ps1') + '" -Source "' + RemoveBackslash(Source) +
       '" -NexusDir "' + AddBackslash(RemoveBackslashUnlessRoot(Location)) + 'Nexus" -Contract {#StringContract}', ErrorText) then
    Log('Packages update done')
  else
    Log('Packages update failed: ' + ErrorText);
end;

function InitializeSetup: Boolean;
var
  Source: String;
begin
  UseWindowsPowerShellModulePath;
  Source := ExpandConstant('{param:PACKAGES|}');
  if Source <> '' then
  begin
    InstallPackagesOnly(Source);
    Result := False;
    Exit;
  end;
  QuickMode := HasSwitch('QUICK');
  Result := True;
end;

{ ---------- wizard ---------- }

procedure InitializeWizard;
#if Light == "1"
var
  SignInButton: TNewButton;
#endif
begin
  if RegQueryStringValue(HKLM64, UninstallKey, 'DisplayVersion', InstalledVersion)
     and RegQueryStringValue(HKLM64, UninstallKey, 'UninstallString', InstalledUninstaller) then
  begin
    InstalledUninstaller := RemoveQuotes(InstalledUninstaller);
    if RegQueryStringValue(HKLM64, UninstallKey, 'InstallLocation', InstalledDir) then
      InstalledDir := RemoveBackslashUnlessRoot(InstalledDir)
    else
      InstalledDir := ExtractFileDir(InstalledUninstaller);
    CreateMaintenancePage;
  end
  else
  begin
    InstalledVersion := '';
    InstalledDir := '';
  end;

  { Right at the start, as many installers do: before anything else is asked. }
  if IsInstalled then
    CleanPage := CreateInputOptionPage(MaintenancePage.ID, 'Saved data', 'Auris has saved settings and Pod associations on this PC.',
      'Keep them unless you want to start over.', False, False)
  else
    CleanPage := CreateInputOptionPage(wpWelcome, 'Saved data', 'An earlier Auris installation left its saved settings and Pod associations on this PC.',
      'Keep them unless you want to start over.', False, False);
  CleanPage.Add('Delete saved data first (clean install, including Auris Nexus''s settings for your account)');
  CleanPage.Values[0] := False;

  UserModePage := CreateInputOptionPage(wpSelectDir,
    'Who uses this PC?', 'Decides which Windows sessions may control Auris.',
    'This is fixed at install time; run Setup again to change it.', True, False);
  UserModePage.Add('Only me: only the session at this PC''s screen can use Auris (recommended)');
  UserModePage.Add('Several people: any signed-in session can use Auris, including Remote Desktop and ' +
    'users switched to the background');
  if PreviouslyMultiUser then UserModePage.SelectedValueIndex := 1 else UserModePage.SelectedValueIndex := 0;

#if Light == "1"
  AccessPage := CreateInputQueryPage(UserModePage.ID,
    'GitHub access', 'This installer downloads Auris from a private GitHub repository.',
    'Sign in with your browser, or paste a fine-grained personal access token with "Contents: Read-only" on {#Repo}.');
  AccessPage.Add('Personal access token:', True);

  SignInButton := TNewButton.Create(AccessPage);
  SignInButton.Parent := AccessPage.Surface;
  SignInButton.Caption := 'Sign in with GitHub in the browser...';
  SignInButton.Top := AccessPage.Edits[0].Top + AccessPage.Edits[0].Height + ScaleY(16);
  SignInButton.Width := ScaleX(260);
  SignInButton.Height := ScaleY(26);
  SignInButton.OnClick := @SignInButtonClick;
  SignInButton.Enabled := '{#GitHubClientId}' <> '';

  AccessStatusLabel := TNewStaticText.Create(AccessPage);
  AccessStatusLabel.Parent := AccessPage.Surface;
  AccessStatusLabel.Top := SignInButton.Top + SignInButton.Height + ScaleY(12);
  AccessStatusLabel.Caption := '';

  MicrosoftDownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), 'Downloading prerequisites from Microsoft...', nil);
  GitHubDownloadPage := CreateOutputMarqueeProgressPage(SetupMessage(msgWizardPreparing), 'Downloading Auris from GitHub...');
  PackListPage := CreateOutputMarqueeProgressPage(SetupMessage(msgWizardPreparing), 'Getting the list of languages from GitHub...');
  { After GitHub access: the light installer needs it to read the list of packs. }
  LanguagePage := CreateInputOptionPage(AccessPage.ID,
#else
  LanguagePage := CreateInputOptionPage(UserModePage.ID,
#endif
    'Languages', 'Auris Nexus is always available in English.',
    'Languages to install:', False, False);
  ReadPreviousLanguages;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  { Repair / upgrade keeps both folders and the single/multi-user answer; Change is what shows them. }
  Result := IsRepair and ((PageID = wpSelectDir) or (PageID = wpSelectProgramGroup) or (PageID = UserModePage.ID));
  if PageID = CleanPage.ID then Result := QuickMode or not DirExists(DataDir);
#if Light == "1"
  if PageID = AccessPage.ID then
  begin
    CheckAutomaticAccess;
    Result := AccessGranted;
  end;
#endif
  { Loaded even when skipped: Repair / upgrade keeps the installed languages, refreshed to their newest pack. }
  if PageID = LanguagePage.ID then
  begin
    LoadPacks;
    Result := IsRepair or not HasOptionalPacks;
  end;
  { /QUICK is a Repair / upgrade that shows nothing it can avoid: only the access page, when GitHub needs a sign-in,
    and the progress. wpReady is not skipped but passed by itself (CurPageChanged), because the light installer
    downloads on leaving it. }
  { The Tasks page (desktop icon) is skipped too: Inno keeps the previous installation's answer. }
  if QuickMode and ((PageID = wpWelcome) or (PageID = wpSelectTasks) or (PageID = wpFinished)
     or (IsInstalled and (PageID = MaintenancePage.ID))) then
    Result := True;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  { Posted, not called: a click run from inside CurPageChanged comes before the page is live and is ignored. }
  if QuickMode and (CurPageID = wpReady) then
    PostMessage(WizardForm.NextButton.Handle, BM_CLICK, 0, 0);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
#if Light == "1"
var
  ErrorText: String;
#endif
begin
  Result := True;
  if IsInstalled then
    if CurPageID = MaintenancePage.ID then
    begin
      Result := MaintenanceNext;
      Exit;
    end;
  if CurPageID = wpSelectDir then
  begin
    Result := CheckInstallDir(WizardDirValue);
    if not Result then Exit;
  end;
#if Light == "1"
  if (CurPageID = AccessPage.ID) and not AccessGranted then
  begin
    if (Trim(AccessPage.Values[0]) <> '') and CanReadRelease(Trim(AccessPage.Values[0])) then
    begin
      GitHubToken := Trim(AccessPage.Values[0]);
      AccessGranted := True;
    end
    else
    begin
      MsgBox('Auris Setup still cannot read {#Repo}. Sign in with the browser, or check the token''s access.', mbError, MB_OK);
      Result := False;
    end;
  end;

  if CurPageID = wpReady then
  begin
    NeedDotNet := not IsDotNet10Installed;
    NeedWebView2 := not IsWebView2Installed;
    MicrosoftDownloadPage.Clear;
    if NeedDotNet then MicrosoftDownloadPage.Add('https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe', DotNetInstaller, '');
    if NeedWebView2 then MicrosoftDownloadPage.Add('https://go.microsoft.com/fwlink/p/?LinkId=2124703', WebView2Installer, '');
    if NeedDotNet or NeedWebView2 then
    begin
      MicrosoftDownloadPage.Show;
      try
        try
          MicrosoftDownloadPage.Download;
        except
          if not MicrosoftDownloadPage.AbortedByUser then
            MsgBox('Downloading prerequisites failed: ' + GetExceptionMessage, mbError, MB_OK);
          Result := False;
        end;
      finally
        MicrosoftDownloadPage.Hide;
      end;
      if not Result then Exit;
    end;

    { A page of its own while downloading: otherwise the Ready page stays up with an Install button that looks
      clickable — and in /QUICK, where the click was made for the user, looks like it is waiting for one. }
    GitHubDownloadPage.Show;
    try
      GitHubDownloadPage.Animate;
      if not DownloadFromGitHub(ErrorText) then
      begin
        MsgBox('Downloading Auris failed:' + #13#10#13#10 + ErrorText, mbError, MB_OK);
        Result := False;
        Exit;
      end;

      { A language that fails to download is not worth stopping for: InstallPacks reports it and Nexus shows English. }
      if not DownloadPacks(ErrorText) then
        Log('Downloading language packs failed: ' + ErrorText);
    finally
      GitHubDownloadPage.Hide;
    end;
  end;
#endif
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ErrorText: String;
begin
  Result := '';
  CloseNexus;
  ExtractTemporaryFile(ProvisionScript);
  if not RunProvision('-Action Stop', ErrorText) then
  begin
    Result := 'Auris Service could not be stopped:' + #13#10 + ErrorText;
    Exit;
  end;

  { Clean install: what the uninstaller's "delete saved data" removes, with Service stopped so nothing is open.
    Provisioning recreates the data directory; the single/multi-user answer was read before, so a Repair keeps it. }
  if CleanPage.Values[0] and not QuickMode then
  begin
    { The machine-wide data here; this user's Auris Nexus data by provision.ps1, which removes it as that user —
      an elevated installer does not see the user's real profile with Windows 11's Administrator Protection. }
    Log('Clean install: deleting ' + DataDir);
    if not DeleteFolderPatiently(DataDir) then
    begin
      Result := 'The saved data in ' + DataDir + ' could not be deleted.';
      Exit;
    end;
    if not RunProvision('-Action RemoveUserData', ErrorText) then
      Log('Clean install: removing this user''s Auris Nexus data failed: ' + ErrorText);
  end;

  { Brings state.json up to the schema major this Service reads, with Service stopped (migrate-state.ps1); after a
    clean install there is no file and it does nothing. A failure stops here, before anything is replaced. }
  ExtractTemporaryFile('migrate-state.ps1');
  if not RunPowerShell('-File "' + ExpandConstant('{tmp}\') + 'migrate-state.ps1" -ExpectedMajor {#StateSchemaMajor} -DataDir "' + DataDir + '"', ErrorText) then
  begin
    Result := 'The saved data in ' + DataDir + ' could not be updated for this version:' + #13#10 + ErrorText;
    Exit;
  end;

#if Light != "1"
  NeedDotNet := not IsDotNet10Installed;
  NeedWebView2 := not IsWebView2Installed;
  if NeedDotNet then ExtractTemporaryFile(DotNetInstaller);
  if NeedWebView2 then ExtractTemporaryFile(WebView2Installer);
#endif
  if NeedDotNet then
  begin
    Result := RunPrerequisite(ExpandConstant('{tmp}\') + DotNetInstaller, '/install /quiet /norestart', '.NET 10 Windows Desktop Runtime');
    if Result <> '' then Exit;
  end;
  if NeedWebView2 then
    Result := RunPrerequisite(ExpandConstant('{tmp}\') + WebView2Installer, '/silent /install', 'WebView2 Runtime');
end;

{ The package cache: this installer, kept as Setup\Auris-Setup.exe in the installation so Apps & Features' Modify and the Start
  menu's "Modify Auris" work without downloading it again. Whichever variant ran is kept, so a light installation
  stays one that needs the internet to modify, and a full one does not. Not when it is that copy running. }
procedure CacheInstaller;
var
  Target: String;
begin
  Target := ExpandConstant('{app}\Setup\{#CachedSetup}');
  if SamePath(ExpandConstant('{srcexe}'), Target) then Exit;
  if FileCopy(ExpandConstant('{srcexe}'), Target, False) then
    Log('Kept this installer as ' + Target)
  else
    Log('Could not keep this installer as ' + Target);
end;

{ After Inno has written its uninstall entry. The variant tells Auris Nexus which installer to download for an
  update (docs/setup/11-implementation.md §11); ModifyPath and NoModify=0 are what give Apps & Features a Modify button. }
procedure WriteUninstallEntryExtras;
begin
  RegWriteStringValue(HKLM64, UninstallKey, 'AurisInstallerVariant', '{#Variant}');
  RegWriteStringValue(HKLM64, UninstallKey, 'ModifyPath', '"' + ExpandConstant('{app}\Setup\{#CachedSetup}') + '"');
  RegWriteDWordValue(HKLM64, UninstallKey, 'NoModify', 0);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Arguments, ErrorText: String;
  ResultCode: Integer;
begin
  if CurStep = ssDone then
  begin
    { /QUICK skips the Finished page and its launch checkbox; Nexus comes back on its own, as the user who ran it. }
    if QuickMode then
      ExecAsOriginalUser(ExpandConstant('{app}\Nexus\') + NexusExe, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
    Exit;
  end;
  if CurStep <> ssPostInstall then Exit;

  CacheInstaller;
  WriteUninstallEntryExtras;

#if Light == "1"
  if not ExtractZip(ExpandConstant('{tmp}\{#ServiceZip}'), ExpandConstant('{app}\Service'), ErrorText)
     or not ExtractZip(ExpandConstant('{tmp}\{#NexusZip}'), ExpandConstant('{app}\Nexus'), ErrorText) then
  begin
    MsgBox('Extracting Auris failed:' + #13#10#13#10 + ErrorText, mbError, MB_OK);
    Exit;
  end;
#endif
  InstallPacks;

  Arguments := '-Action Install -ServiceExe "' + ExpandConstant('{app}\Service\Auris.Service.exe') + '"' +
    ' -InstallDir "' + ExpandConstant('{app}') + '"';
  if UserModePage.SelectedValueIndex = 1 then Arguments := Arguments + ' -MultiUser';
  if not RunProvision(Arguments, ErrorText) then
  begin
    MsgBox('Auris was copied, but setting up Auris Service failed:' + #13#10#13#10 + ErrorText + #13#10 +
      'The full log is in the Setup log (run Setup with /LOG to keep it).', mbError, MB_OK);
    Exit;
  end;

  { Only once the service points at the new folder: until then the old copy is the working one. }
  RemovePreviousInstallDir;
end;

{ ---------- uninstall (docs/setup/05-install-steps.md §5) ---------- }

function InitializeUninstall: Boolean;
begin
  UseWindowsPowerShellModulePath;
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Arguments, ErrorText: String;
  ResultCode, I: Integer;
  Output: TExecOutput;
begin
  if CurUninstallStep <> usUninstall then Exit;

  UninstallDeleteData := (not UninstallSilent) and
    (MsgBox('Also delete Auris''s saved data?' + #13#10#13#10 +
      'This removes Pod associations and settings (' + ExpandConstant('{commonappdata}\Auris') + ') and ' +
      'Auris Nexus''s own settings and logs for your account. Keep them if you plan to reinstall.',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES);

  CloseNexus;
  Arguments := '-Action Uninstall';
  if UninstallDeleteData then Arguments := Arguments + ' -DeleteData';
  // The uninstaller has no temporary copy of the script; it runs the installed one, before files are removed.
  Log('powershell provision ' + Arguments);
  if not ExecAndCaptureOutput(PowerShellExe, '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
       ExpandConstant('{app}\Setup\') + ProvisionScript + '" ' + Arguments, '', SW_HIDE, ewWaitUntilTerminated, ResultCode, Output)
     or (ResultCode <> 0) then
  begin
    for I := 0 to GetArrayLength(Output.StdErr) - 1 do ErrorText := ErrorText + Output.StdErr[I] + #13#10;
    if not UninstallSilent then
      MsgBox('Removing Auris Service reported a problem:' + #13#10#13#10 + ErrorText, mbError, MB_OK);
  end;

  { provision.ps1 -DeleteData also removes Auris Nexus's data for the user at the console, as that user. }
end;
