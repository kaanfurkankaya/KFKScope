[Setup]
AppId=KFKScope
AppName=KFKScope
AppVersion={#AppVersion}
AppPublisher=KFKScope
AppVerName=KFKScope {#AppVersion}
VersionInfoVersion={#AppVersion}
VersionInfoDescription=KFKScope çevrimdışı kurulum
DefaultDirName={localappdata}\Programs\KFKScope
DefaultGroupName=KFKScope
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.19045
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
SetupIconFile={#ProjectRoot}\src\ScopeDesk\scope.ico
UninstallDisplayIcon={app}\Uygulama\KFKScope.exe
OutputDir={#OutputDir}
OutputBaseFilename=KFKScope-Kurulum-{#AppVersion}-x64
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
SetupLogging=yes
RestartApplications=no

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "drivers"; Description: "USB–RS232 sürücülerini kur (FTDI, CH340/CH341, CP210x)"; GroupDescription: "Cihaz bağlantısı"
Name: "desktopicon"; Description: "Masaüstü kısayolu oluştur"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}\Uygulama"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#DriverDir}\*"; DestDir: "{app}\drivers"; Flags: ignoreversion recursesubdirs
Source: "{#GuidePath}"; DestDir: "{app}\EskiUyg"; Flags: ignoreversion
Source: "{#ProjectRoot}\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\KFKScope"; Filename: "{app}\Uygulama\KFKScope.exe"; WorkingDir: "{app}"
Name: "{group}\KFKScope Demo"; Filename: "{app}\Uygulama\KFKScope.exe"; Parameters: "--demo"; WorkingDir: "{app}"
Name: "{userdesktop}\KFKScope"; Filename: "{app}\Uygulama\KFKScope.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Uygulama\KFKScope.exe"; Description: "KFKScope'u aç"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[Code]
var
  DriverRestartRequired: Boolean;

procedure CurStepChanged(CurStep: TSetupStep);
var
  PnpUtilPath, DriverDir, DriverStatus: String;
  ExitCode: Integer;
begin
  if (CurStep <> ssPostInstall) or not WizardIsTaskSelected('drivers') then
    Exit;

  DriverDir := ExpandConstant('{app}\drivers');
  PnpUtilPath := ExpandConstant('{sysnative}\pnputil.exe');
  WizardForm.StatusLabel.Caption := 'USB–RS232 sürücüleri kuruluyor…';
  Log('Staging the bundled USB serial drivers with Windows PnPUtil.');

  if not ShellExec('runas', PnpUtilPath, '/add-driver "' + DriverDir + '\*.inf" /install',
    ExpandConstant('{win}'), SW_HIDE, ewWaitUntilTerminated, ExitCode) then
    DriverStatus := 'Sürücü kurulumu başlatılamadı. Windows hata kodu: ' + IntToStr(ExitCode)
  else if ExitCode = 3010 then
    DriverRestartRequired := True
  else if ExitCode <> 0 then
    DriverStatus := 'Sürücü kurulumu Windows hata kodu ' + IntToStr(ExitCode) + ' ile tamamlandı.';

  Log('PnPUtil result: ' + IntToStr(ExitCode));
  if DriverStatus <> '' then
    SuppressibleMsgBox(DriverStatus + #13#10#13#10 +
      'KFKScope kuruldu. Sürücüler kurulum klasöründeki drivers dizininde. ' +
      'Aygıt Yöneticisi üzerinden bu dizini göstererek sürücüyü kurabilirsiniz.',
      mbInformation, MB_OK, IDOK);
end;

function NeedRestart: Boolean;
begin
  Result := DriverRestartRequired;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupCommand: String;
begin
  if CurUninstallStep <> usUninstall then
    Exit;

  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run',
    'KFKScope', StartupCommand) and
    (CompareText(StartupCommand, ExpandConstant('"{app}\Uygulama\KFKScope.exe"')) = 0) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'KFKScope');
end;
