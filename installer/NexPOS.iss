; NexPOS Windows Installer Script (Inno Setup 6 / 7)
; 设计原则（D-044 / D-045 / D-046）：
; 1. 统一总根目录布局（方案一）：默认优先推荐 D:\NexPOS（无 D 盘回退 C:\NexPOS），允许用户自选任意非系统保护盘符：
;      <Root>\app\     —— 主程序与依赖 DLL（升级仅更新此子目录）
;      <Root>\data\    —— 业务数据库 nexpos.db、商品媒体 assets\、挂单与暂存目录（升级/卸载绝不覆盖或删除）
;      <Root>\backup\  —— 本地热备与 pre-restore 归档（脱离系统盘，升级/卸载绝不删除）
;      <Root>\logs\    —— 运行日志 nexpos-yyyyMMdd.log（升级/卸载绝不删除）
; 2. 固定永久 AppId 原地升级，不清空根目录；
; 3. 通过 AppMutex 检测运行中的 NexPOS 实例，防止 SQLite 文件占用；
; 4. app\appsettings.json 使用 onlyifdoesntexist，升级绝不覆盖门店自定义配置；
; 5. 拦截 Program Files / Windows 等系统写保护目录，以及误选 \app 子目录造成的套娃路径。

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
; 默认无需管理员提权，推荐安装到 D:\NexPOS（脱离 C 盘）
PrivilegesRequired=lowest
DefaultDirName={code:GetDefaultInstallRoot}
DefaultGroupName={#MyAppName}
DisableDirPage=no
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
UsePreviousGroup=yes
; 升级/卸载前检测单实例互斥锁并提示关闭正在运行的程序，防止 SQLite 锁死
AppMutex=Local\NexPOS.SingleInstance
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
SetupIconFile=..\src\NexPOS.Desktop\Assets\Brand\nexpos.ico
UninstallDisplayIcon={app}\app\{#MyAppExeName}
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

[Dirs]
; 首次安装自动创建四个职责隔离的子目录；升级与卸载绝不删除 data/backup/logs 中的门店数据
Name: "{app}\app"
Name: "{app}\data"
Name: "{app}\data\assets"
Name: "{app}\backup"
Name: "{app}\logs"

[Files]
; 首次安装释放 app\appsettings.json；升级安装保留用户已修改的配置，绝不覆盖
Source: "{#PublishDir}\appsettings.json"; DestDir: "{app}\app"; Flags: ignoreversion onlyifdoesntexist
; 主程序及依赖仅释放到 {app}\app，与 data/backup/logs 彻底隔离（排除 appsettings.json 与 .pdb）
Source: "{#PublishDir}\*"; DestDir: "{app}\app"; Excludes: "appsettings.json,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"; Tasks: desktopicon

[Run]
Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function GetDefaultInstallRoot(Param: string): string;
begin
  if DirExists('D:\') then
    Result := 'D:\NexPOS'
  else
    Result := 'C:\NexPOS';
end;

function IsPathInsideDir(const Candidate, BaseDir: string): Boolean;
var
  NormCandidate, NormBase: string;
begin
  NormCandidate := Uppercase(RemoveBackslashUnlessRoot(Candidate));
  NormBase := Uppercase(RemoveBackslashUnlessRoot(BaseDir));
  Result := (NormCandidate = NormBase) or (Pos(NormBase + '\', NormCandidate) = 1);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  SelectedDir, LeafName, ParentDir: string;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    SelectedDir := RemoveBackslashUnlessRoot(Trim(WizardDirValue));

    if IsPathInsideDir(SelectedDir, ExpandConstant('{commonpf}')) or
       IsPathInsideDir(SelectedDir, ExpandConstant('{commonpf32}')) or
       IsPathInsideDir(SelectedDir, ExpandConstant('{win}')) then
    begin
      MsgBox(
        'NexPOS stores program, data, backup, and log subfolders under the selected root directory.' + #13#10 +
        'Please do not install into a write-protected Windows system folder (such as Program Files).' + #13#10 +
        'Recommended path: D:\NexPOS (or C:\NexPOS).',
        mbError, MB_OK);
      Result := False;
      Exit;
    end;

    LeafName := Uppercase(ExtractFileName(SelectedDir));
    if LeafName = 'APP' then
    begin
      ParentDir := ExtractFileDir(SelectedDir);
      if ParentDir <> '' then
      begin
        WizardForm.DirEdit.Text := ParentDir;
        MsgBox(
          'Please select the NexPOS root folder (for example D:\NexPOS) rather than the "app" subfolder.' + #13#10 +
          'The path has been adjusted to: ' + ParentDir + #13#10 +
          'Click Next again to confirm.',
          mbInformation, MB_OK);
        Result := False;
        Exit;
      end;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RootDir: string;
begin
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
  begin
    RootDir := ExpandConstant('{app}');
    MsgBox(
      'NexPOS program has been uninstalled.' + #13#10 + #13#10 +
      'To protect store business data, the following folders are preserved under:' + #13#10 +
      RootDir + #13#10 +
      '  - data (database and media)' + #13#10 +
      '  - backup (local backup archives)' + #13#10 +
      '  - logs (application logs)' + #13#10 + #13#10 +
      'Delete those folders manually only if you intend to remove all data permanently.',
      mbInformation, MB_OK);
  end;
end;

// 严禁添加 [UninstallDelete] 删除 {app}\data、{app}\backup 或 {app}\logs，确保卸载/重装绝不丢失门店业务数据。
