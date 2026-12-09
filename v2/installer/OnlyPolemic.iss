#ifndef Payload
  #error Payload folder missing.
#endif
#define Product "OnlyPolemic"
#define Version "2.1.0"
[Setup]
AppId={{E8DDB6FE-9EE9-4B5E-B9B2-5BB95FD61092}
AppName={#Product}
AppVersion={#Version}
AppPublisher={#Product}
AppVerName={#Product} {#Version}
DefaultDirName={localappdata}\Programs\OnlyPolemic
DefaultGroupName=OnlyPolemic
PrivilegesRequired=lowest
MinVersion=10.0.19041
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
DisableProgramGroupPage=yes
SetupIconFile=..\src\TelegramPoster.Desktop\Brand\OnlyPolemic.ico
UninstallDisplayIcon={app}\TelegramAutoPosterV2.exe
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
OutputBaseFilename=OnlyPolemic-Setup-2.1.0-win-x64
VersionInfoVersion=2.1.0.0
InfoBeforeFile=PRIMEIROS-PASSOS.txt

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na Área de Trabalho"
Name: "ffmpeg"; Description: "Instalar FFmpeg para cortes e marca-d’água (WinGet, requer internet)"; Flags: unchecked; Check: WingetReady

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\OnlyPolemic"; Filename: "{app}\TelegramAutoPosterV2.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\OnlyPolemic"; Filename: "{app}\TelegramAutoPosterV2.exe"; WorkingDir: "{app}"; Tasks: desktopicon
Name: "{group}\Primeiros passos"; Filename: "{app}\PRIMEIROS-PASSOS.txt"

[Run]
Filename: "{localappdata}\Microsoft\WindowsApps\winget.exe"; Parameters: "install --id Gyan.FFmpeg.Essentials --exact --source winget --scope user --accept-package-agreements --accept-source-agreements --disable-interactivity"; StatusMsg: "Instalando o FFmpeg pelo WinGet…"; Flags: waituntilterminated skipifsilent; Tasks: ffmpeg; Check: WingetReady
Filename: "{app}\TelegramAutoPosterV2.exe"; Description: "Abrir OnlyPolemic"; Flags: nowait postinstall skipifsilent

[Code]
function WingetReady: Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\Microsoft\WindowsApps\winget.exe'));
end;

