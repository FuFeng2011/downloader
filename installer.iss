[Setup]
; 独立 AppId，旧版安装与原快捷方式保持原样，不覆盖、不联动卸载。
AppId={{C1B81D4F-357B-4953-9FC0-47B05CE41E7B}
AppName=扶风下载器
AppVersion=2.0.4
VersionInfoVersion=2.0.4
AppPublisher=扶风
DefaultDirName={localappdata}\Programs\FufengNext
DefaultGroupName=扶风下载器 2.0
UninstallDisplayIcon={app}\FufengNext.exe
OutputDir=release
OutputBaseFilename=扶风下载器_2.0.4_安装程序
SetupIconFile=Assets\fufeng.ico
Compression=lzma2/ultra64
LZMANumFastBytes=273
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
CloseApplications=yes
RestartApplications=no
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Files]
Source: "dist\2.0.4\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion
; 安装时直接准备好扩展文件，首次使用无需在设置里手动准备。
Source: "dist\2.0.4\browser-extension\*"; DestDir: "{localappdata}\FufengNext\BrowserExtension"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\扶风下载器 2.0"; Filename: "{app}\FufengNext.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\扶风下载器 2.0"; Filename: "{app}\FufengNext.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加选项:"
Name: "autostart"; Description: "开机自动启动（静默驻留托盘）"; GroupDescription: "附加选项:"; Flags: unchecked

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "FufengNext"; ValueData: """{app}\FufengNext.exe"" --autostart"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\FufengNext.exe"; Description: "启动扶风下载器"; Flags: nowait postinstall skipifsilent
