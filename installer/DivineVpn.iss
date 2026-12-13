#ifndef AppVersion
  #define AppVersion "1.4.0"
#endif

[Setup]
AppId={{8F6A2E7C-4D3B-4B9E-9A51-5A8D32F12000}
AppName=DivineVpn
AppVersion={#AppVersion}
AppVerName=DivineVpn {#AppVersion}
AppPublisher=DivineVpn
DefaultDirName={autopf}\DivineVpn
DefaultGroupName=DivineVpn
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
CloseApplications=force
CloseApplicationsFilter=DivineVpn.exe,sing-box.exe,xray.exe
RestartApplications=yes
SetupIconFile=..\desktop\DivineVpn.Desktop\Assets\divine-logo.ico
UninstallDisplayIcon={app}\DivineVpn.exe
OutputDir=..\dist
OutputBaseFilename=DivineVpn-Setup-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\dist\windows\DivineVpn.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\DivineVpn"; Filename: "{app}\DivineVpn.exe"
Name: "{autodesktop}\DivineVpn"; Filename: "{app}\DivineVpn.exe"; Tasks: desktopicon

[Run]
Filename: "{cmd}"; Parameters: "/c netsh advfirewall firewall delete rule name=""DivineVpn App"" >nul 2>&1 & netsh advfirewall firewall add rule name=""DivineVpn App"" dir=in action=allow program=""{app}\DivineVpn.exe"" enable=yes profile=any >nul 2>&1 & netsh advfirewall firewall add rule name=""DivineVpn App"" dir=out action=allow program=""{app}\DivineVpn.exe"" enable=yes profile=any >nul 2>&1"; Flags: runhidden waituntilterminated; Check: IsAdminInstallMode
Filename: "{app}\DivineVpn.exe"; Description: "{cm:LaunchProgram,DivineVpn}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
Filename: "{cmd}"; Parameters: "/c taskkill /F /IM sing-box.exe >nul 2>&1 & taskkill /F /IM xray.exe >nul 2>&1 & taskkill /F /IM DivineVpn.exe >nul 2>&1 & netsh advfirewall firewall delete rule name=""DivineVpn App"" >nul 2>&1 & netsh advfirewall firewall delete rule name=""DivineVpn sing-box Core"" >nul 2>&1 & netsh advfirewall firewall delete rule name=""DivineVpn xray Core"" >nul 2>&1"; Flags: runhidden waituntilterminated; RunOnceId: "CleanupDivineVpn"

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\DivineVpn\core"
