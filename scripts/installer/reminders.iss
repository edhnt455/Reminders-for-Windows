; Inno Setup script for Reminders for Windows.
;
; The app includes .NET and the Windows App SDK. Apple device sign-in also
; needs the separately installed Evergreen WebView2 Runtime.
;
; Driven by scripts/build-installer.ps1, which supplies AppVersion, Arch,
; SourceDir, OutputDir, IconFile and LanguageDir. Do not run ISCC against this file directly.

#ifndef AppVersion
  #error AppVersion must be supplied by build-installer.ps1
#endif
#ifndef Arch
  #error Arch must be supplied by build-installer.ps1
#endif
#ifndef SourceDir
  #error SourceDir must be supplied by build-installer.ps1
#endif
#ifndef OutputDir
  #error OutputDir must be supplied by build-installer.ps1
#endif
#ifndef IconFile
  #error IconFile must be supplied by build-installer.ps1
#endif
#ifndef LanguageDir
  #error LanguageDir must be supplied by build-installer.ps1
#endif

[Setup]
; A stable GUID keeps upgrades in place instead of stacking side-by-side
; entries in Apps & Features. Never change it for this product.
AppId={{7C4E1E2A-9F3B-4D5C-8A61-2B0E7F9C4A13}
AppName=Reminders for Windows
AppVersion={#AppVersion}
AppVerName=Reminders for Windows {#AppVersion}
AppPublisher=Paul Savvas
AppPublisherURL=https://paulsavvas.com
AppSupportURL=https://github.com/Psavvas/Reminders-for-Windows/issues
AppUpdatesURL=https://github.com/Psavvas/Reminders-for-Windows/releases
VersionInfoVersion={#AppVersion}

; Per-user install: no UAC prompt, and it matches where the app already keeps
; its data (%LOCALAPPDATA%\RemindersSync). A machine-wide install would need
; admin for no benefit, since nothing here is shared between users.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\Reminders for Windows
DefaultGroupName=Reminders for Windows
DisableProgramGroupPage=yes
AllowNoIcons=yes

OutputDir={#OutputDir}
OutputBaseFilename=Reminders-for-Windows-{#Arch}-Setup
SetupIconFile={#IconFile}
UninstallDisplayIcon={app}\Reminders.exe
UninstallDisplayName=Reminders for Windows

; The app holds the SQLite cache open, so an upgrade over a running install
; would otherwise fail on locked binaries. Restart Manager asks the running
; instance to close instead, which needs no cooperation from the app itself.
CloseApplications=yes
CloseApplicationsFilter=Reminders.exe,reminders-sidecar.exe
RestartApplications=no

Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The WinUI runtime ships inside the publish output, so the payload is large;
; solid LZMA2 keeps the download reasonable.

#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

; Windows 10 1809, matching TargetPlatformMinVersion in the csproj.
MinVersion=10.0.17763

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "Start Reminders for Windows when I sign in"; GroupDescription: "Startup"; Flags: unchecked
Name: "webview2"; Description: "Install Microsoft Edge WebView2 Runtime (requires internet)"; GroupDescription: "Apple device sign-in"; Check: OfferWebView2

[Files]
; The selected resource index is installed with the same name as the portable index.
Source: "{#SourceDir}\*"; Excludes: "\Reminders.pri,\installed-language.txt"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\Reminders.pri"; DestDir: "{app}"; Flags: ignoreversion; Check: InstallLanguage('all')
#include AddBackslash(LanguageDir) + "language-files.iss"
Source: "{#LanguageDir}\MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Tasks: webview2

[InstallDelete]
; Remove only this app's old shortcuts when upgrading to the new display name.
Type: files; Name: "{autoprograms}\Cloud Reminder Sync\Cloud Reminder Sync.lnk"
Type: files; Name: "{autoprograms}\Cloud Reminder Sync\{cm:UninstallProgram,Cloud Reminder Sync}.lnk"
Type: files; Name: "{autodesktop}\Cloud Reminder Sync.lnk"
Type: files; Name: "{userstartup}\Cloud Reminder Sync.lnk"
Type: files; Name: "{autoprograms}\iCloud Reminders\iCloud Reminders.lnk"
Type: files; Name: "{autoprograms}\iCloud Reminders\{cm:UninstallProgram,iCloud Reminders}.lnk"
Type: files; Name: "{autodesktop}\iCloud Reminders.lnk"
Type: files; Name: "{userstartup}\iCloud Reminders.lnk"

[Icons]
Name: "{group}\Reminders for Windows"; Filename: "{app}\Reminders.exe"
Name: "{group}\{cm:UninstallProgram,Reminders for Windows}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Reminders for Windows"; Filename: "{app}\Reminders.exe"; Tasks: desktopicon
Name: "{userstartup}\Reminders for Windows"; Filename: "{app}\Reminders.exe"; Parameters: "--background"; Tasks: startup

[Run]
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing Microsoft Edge WebView2 Runtime..."; Tasks: webview2; Flags: skipifsilent waituntilterminated; Check: OfferWebView2; AfterInstall: CheckWebView2Install
Filename: "{app}\Reminders.exe"; Description: "{cm:LaunchProgram,Reminders for Windows}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Reminders.exe"; Flags: nowait; Check: IsAppUpdate

[INI]
Filename: "{app}\installer-installation.txt"; Section: "Installation"; Key: "Type"; String: "InnoSetup"; Flags: uninsdeleteentry uninsdeletesectionifempty

[Code]
var
  AppLanguagePage: TInputOptionWizardPage;
  AppLanguageTags: TStringList;
  RequestedAppLanguage: String;

function IsAppUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/UPDATE') = 0 then
      Result := True;
end;

function HasWebView2(Root: Integer): Boolean;
var
  Version: String;
  PackedVersion: Int64;
begin
  Result := RegQueryStringValue(Root,
    'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
    and StrToVersion(Version, PackedVersion) and (PackedVersion > 0);
end;

function WebView2Installed: Boolean;
begin
  { EdgeUpdate uses the 32-bit registry view for machine-wide installs. }
  Result := HasWebView2(HKLM32) or HasWebView2(HKCU);
end;

function OfferWebView2: Boolean;
begin
  Result := not WizardSilent and not IsAppUpdate and not WebView2Installed;
end;

procedure CheckWebView2Install;
begin
  if not WebView2Installed then
    SuppressibleMsgBox('Reminders was installed, but WebView2 setup did not finish. ' +
      'To sign in with an Apple device, connect to the internet and use the WebView2 download link in Reminders.',
      mbInformation, MB_OK, IDOK);
end;

procedure AddAppLanguage(const Tag, DisplayName: String);
begin
  AppLanguageTags.Add(Tag);
  AppLanguagePage.Add(DisplayName);
end;

function InstallLanguage(const Tag: String): Boolean;
begin
  Result := CompareText(AppLanguageTags[AppLanguagePage.SelectedValueIndex], Tag) = 0;
end;

procedure InitializeWizard;
var
  DefaultLanguage: String;
  SelectedIndex: Integer;
begin
  AppLanguagePage := CreateInputOptionPage(wpSelectDir, 'App language',
    'Choose which language files to install.',
    'English is always included. Choose All languages to switch freely in the app.',
    True, True);
  AppLanguageTags := TStringList.Create;
#include AddBackslash(LanguageDir) + "language-options.iss"
  AddAppLanguage('all', 'All languages');

  RequestedAppLanguage := Lowercase(ExpandConstant('{param:APPLANGUAGE|}'));
  DefaultLanguage := GetPreviousData('AppLanguage', '');
  if (DefaultLanguage = '') and IsAppUpdate then
    DefaultLanguage := 'all';
  if RequestedAppLanguage <> '' then
    DefaultLanguage := RequestedAppLanguage;
  SelectedIndex := AppLanguageTags.IndexOf(DefaultLanguage);
  if SelectedIndex < 0 then
    SelectedIndex := AppLanguageTags.IndexOf('en-us');
  AppLanguagePage.SelectedValueIndex := SelectedIndex;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if (RequestedAppLanguage <> '') and (AppLanguageTags.IndexOf(RequestedAppLanguage) < 0) then
    Result := 'Invalid /APPLANGUAGE value. Specify a supported language tag or all.';
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SetPreviousData(PreviousDataKey, 'AppLanguage', AppLanguageTags[AppLanguagePage.SelectedValueIndex]);
end;

[UninstallDelete]
Type: files; Name: "{userstartup}\Reminders for Windows.lnk"
Type: files; Name: "{app}\installer-installation.txt"
; Log files the app writes next to its data. Reminder content, settings and the
; sync cache are deliberately left in place so reinstalling does not lose them;
; credentials live in Windows Credential Manager and are never touched here.
Type: filesandordirs; Name: "{localappdata}\RemindersSync\logs"
