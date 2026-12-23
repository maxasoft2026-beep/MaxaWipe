; Инсталатор на MaxaWipe (Inno Setup 6). Прави се с tools\build-release.ps1.
; Слага програмата (с вграден .NET). Английски – пръв и по подразбиране (общото правило); избраният език
; се записва в {app}\language.txt и програмата го взема при първото пускане (без въпрос).
; Деинсталаторът маха и настройките (%APPDATA%\MaxaWipe) – програма за пълно деинсталиране не оставя следи.

#ifndef AppVer
  #define AppVer "1.0.0"
#endif
#define Src "..\publish\MaxaWipe"

[Setup]
AppId={{9BBB9B02-5A9A-4EF5-B583-B048D94FB92D}
AppName=MaxaWipe
AppVersion={#AppVer}
AppVerName=MaxaWipe {#AppVer}
AppPublisher=MaxaSoft
AppPublisherURL=https://maxasoft.app/
AppCopyright=© 2026 MaxaSoft
VersionInfoVersion={#AppVer}
VersionInfoCompany=MaxaSoft
VersionInfoDescription=MaxaWipe Setup
DefaultDirName={autopf}\MaxaWipe
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\release
OutputBaseFilename=MaxaWipe_Setup_{#AppVer}
SetupIconFile=..\src\MaxaWipe.App\Assets\maxawipe.ico
UninstallDisplayIcon={app}\MaxaWipe.exe
UninstallDisplayName=MaxaWipe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Програмата не трябва да работи по време на инсталиране/деинсталиране.
AppMutex=Local\MaxaWipe.App
CloseApplications=no
; Настройките на потребителя (%APPDATA%\MaxaWipe) се махат при деинсталиране – умишлено.
UsedUserAreasWarning=no
ShowLanguageDialog=yes
LanguageDetectionMethod=none
#ifdef Sign
; Подпис Certum Open Source (tools\sign.ps1) – и за деинсталатора. Само с build-release.ps1 -Sign.
SignTool=mwsign
SignedUninstaller=yes
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "bg"; MessagesFile: "compiler:Languages\Bulgarian.isl"

[CustomMessages]
en.DesktopIcon=Desktop icon
bg.DesktopIcon=Икона на работния плот
en.LaunchApp=Start MaxaWipe
bg.LaunchApp=Пусни MaxaWipe

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Src}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\MaxaWipe"; Filename: "{app}\MaxaWipe.exe"
Name: "{autodesktop}\MaxaWipe"; Filename: "{app}\MaxaWipe.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\MaxaWipe.exe"; Description: "{cm:LaunchApp}"; Flags: postinstall nowait skipifsilent unchecked shellexec

[UninstallDelete]
Type: files; Name: "{app}\language.txt"
; Свалените обновления и бележката за последната проверка.
Type: filesandordirs; Name: "{app}\update"
Type: filesandordirs; Name: "{userappdata}\MaxaWipe"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
begin
  // Езикът на инсталатора – за първото пускане на програмата. Тихото обновяване не го сменя.
  if (CurStep = ssPostInstall) and not (WizardSilent and FileExists(ExpandConstant('{app}\language.txt'))) then
    SaveStringToFile(ExpandConstant('{app}\language.txt'), ExpandConstant('{language}'), False);
end;
