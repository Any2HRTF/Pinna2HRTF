#ifndef AppDirectory
  #error Pass the built app folder with /DAppDirectory
#endif
#ifndef OutputDirectory
  #error Pass the output folder with /DOutputDirectory
#endif
#if !FileExists(AppDirectory + "\Pinna2HRTF.exe")
  #error The app folder has no Pinna2HRTF.exe
#endif
#if FileExists(AppDirectory + "\INCOMPLETE-DEVELOPMENT-BUILD.txt")
  #error The app folder holds an incomplete development build
#endif
#define AppVersion GetStringFileInfo(AppDirectory + "\Pinna2HRTF.exe", "ProductVersion")
#define NumericVersion GetVersionNumbersString(AppDirectory + "\Pinna2HRTF.exe")

[Setup]
AppId={{B8B7E1E2-1D6B-4E84-9E3E-4C1F3F2B9A11}
AppName=Pinna2HRTF
AppVersion={#AppVersion}
AppVerName=Pinna2HRTF {#AppVersion}
AppPublisher=Any2HRTF
AppPublisherURL=https://github.com/Any2HRTF/Pinna2HRTF
AppSupportURL=https://github.com/Any2HRTF/Pinna2HRTF/issues
AppUpdatesURL=https://github.com/Any2HRTF/Pinna2HRTF/releases
VersionInfoVersion={#NumericVersion}
VersionInfoProductTextVersion={#AppVersion}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
DefaultDirName={autopf}\Pinna2HRTF
DefaultGroupName=Pinna2HRTF
DisableProgramGroupPage=yes
CloseApplications=yes
RestartApplications=no
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes
LZMANumBlockThreads=4
WizardStyle=modern dynamic
SetupIconFile={#AppDirectory}\app_icon.ico
UninstallDisplayIcon={app}\Pinna2HRTF.exe
OutputDir={#OutputDirectory}
OutputBaseFilename=Pinna2HRTF-{#AppVersion}-Windows_x64

[Tasks]
Name: "startmenu"; Description: "Add to the Start menu"; GroupDescription: "Shortcuts:"
Name: "desktopicon"; Description: "Add to the desktop"; GroupDescription: "Shortcuts:"; Flags: unchecked

[InstallDelete]
Type: filesandordirs; Name: "{app}\HRTFCalculation"; Check: ReplacesInstalledApp
Type: filesandordirs; Name: "{app}\External"; Check: ReplacesInstalledApp
Type: filesandordirs; Name: "{app}\Python"; Check: ReplacesInstalledApp
Type: filesandordirs; Name: "{app}\.venv"; Check: ReplacesInstalledApp

[Files]
Source: "{#AppDirectory}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Pinna2HRTF"; Filename: "{app}\Pinna2HRTF.exe"; WorkingDir: "{app}"; Tasks: startmenu
Name: "{autodesktop}\Pinna2HRTF"; Filename: "{app}\Pinna2HRTF.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Pinna2HRTF.exe"; Description: "Open Pinna2HRTF"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
function ReplacesInstalledApp: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\unins000.exe')) and
    FileExists(ExpandConstant('{app}\Pinna2HRTF.exe')) and
    FileExists(ExpandConstant('{app}\build-revision.txt'));
end;
