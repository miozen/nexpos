; NexPOS Windows Installer Script (Inno Setup 6)
; 设计原则：
; 1. 全部目录与快捷方式统一使用 NexPOS，不含历史旧名称；
; 2. 固定 AppId 实现原地覆盖升级，不清空用户目录；
; 3. 生产数据位于 %LocalAppData%\NexPOS（或外部 WANXIANG_DATA_DIR），与程序目录物理隔离，升级与卸载绝不覆盖或删除数据；
; 4. 通过 AppMutex 检测运行中的 NexPOS 实例，防止 SQLite 文件占用；
; 5. appsettings.json 使用 onlyifdoesntexist，避免升级覆盖门店自定义配置。

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

#ifndef OutputBaseFilename
  #define OutputBaseFilename "NexPOS-Setup-v" + MyAppVersion + "-win-x64"
#endif

#define MyAppName "NexPOS"
#define MyAppPublisher "NexPOS"
#define MyAppExeName "NexPOS.exe"

[Setup]
; 固定永久 AppId，确保后续所有版本执行原地升级而非重复安装
AppId={{8E5F3D2A-9C41-4B78-A2D6-1F7E9B4C3A52}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
; 默认当前用户安装到 %LocalAppData%\Programs\NexPOS（无需 UAC），允许用户自选安装目录
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableDirPage=no
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
UsePreviousGroup=yes
; 升级/卸载前检测单实例互斥锁并提示关闭正在运行的程序，防止 SQLite 锁死
AppMutex=Local\WanxiangPOS.SingleInstance
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
SetupIconFile=..\src\NexPOS.Desktop\Assets\Brand\nexpos.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; 首次安装释放 appsettings.json；升级安装保留用户已修改的配置，绝不覆盖
Source: "{#PublishDir}\appsettings.json"; DestDir: "{app}"; Flags: ignoreversion onlyifdoesntexist
; 其余程序文件按需替换（排除 appsettings.json 与调试符号 .pdb）
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "appsettings.json,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

; 严禁在此添加 [UninstallDelete] 删除 %LocalAppData%\NexPOS 或任何外部数据目录，确保卸载/重装不丢失门店数据。
