; NexPOS Windows Installer Script (Inno Setup 6 / 7)
; 设计原则（D-044 / D-045 / D-046）：
; 1. 统一总根目录布局（方案一）：默认优先推荐 D:\NexPOS（无 D 盘回退 C:\NexPOS），允许用户自选任意非系统保护盘符：
;      <Root>\app\     —— 主程序与依赖 DLL（原地覆盖升级仅更新此子目录）
;      <Root>\data\    —— 业务数据库 nexpos.db、商品媒体 assets\、挂单与暂存目录（升级/卸载绝不覆盖或删除）
;      <Root>\backup\  —— 本地热备与 pre-restore 归档（脱离系统盘，升级/卸载绝不删除）
;      <Root>\logs\    —— 运行日志 nexpos-yyyyMMdd.log（升级/卸载绝不删除）
; 2. 固定永久 AppId 原地覆盖升级：先清理 app\ 下旧版二进制防止残留 DLL，绝不触碰 appsettings.json 与 data/backup/logs；
; 3. 通过 AppMutex 检测运行中的 NexPOS 实例，防止 SQLite 文件占用；
; 4. 拦截 Program Files / Windows 等系统写保护目录，以及误选 \app 子目录造成的套娃路径；
; 5. 卸载仅清理主程序与快捷方式，保留全部业务数据并在卸载完成后弹出中文提示。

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
; 固定永久 AppId，确保后续所有版本执行原地覆盖升级而非重复安装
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
WizardImageFile=assets\wizard-banner.bmp
WizardSmallImageFile=assets\wizard-small.bmp
WizardImageStretch=yes
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Dirs]
; 首次安装自动创建四个职责隔离的子目录；升级与卸载绝不删除 data/backup/logs 中的门店数据
Name: "{app}\app"
Name: "{app}\data"
Name: "{app}\data\assets"
Name: "{app}\backup"
Name: "{app}\logs"

[InstallDelete]
; 原地覆盖升级前仅清理 app\ 下的旧版二进制与运行时清单，防止废弃 DLL 残留；绝不触碰 appsettings.json 与 data/backup/logs
Type: files; Name: "{app}\app\*.dll"
Type: files; Name: "{app}\app\*.exe"
Type: files; Name: "{app}\app\NexPOS.deps.json"
Type: files; Name: "{app}\app\NexPOS.runtimeconfig.json"

[Files]
; 首次安装释放 app\appsettings.json；升级安装保留用户已修改的配置，绝不覆盖
Source: "{#PublishDir}\appsettings.json"; DestDir: "{app}\app"; Flags: ignoreversion onlyifdoesntexist
; 主程序及依赖仅释放到 {app}\app，与 data/backup/logs 彻底隔离（排除 appsettings.json 与 .pdb）
Source: "{#PublishDir}\*"; DestDir: "{app}\app"; Excludes: "appsettings.json,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"; Tasks: desktopicon

[Run]
Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  DRIVE_FIXED = 3;

function GetDriveTypeW(lpRootPathName: string): UINT;
  external 'GetDriveTypeW@kernel32.dll stdcall';

function GetDefaultInstallRoot(Param: string): string;
begin
  // 仅当 D:\ 为本地固定硬盘（非光驱/只读恢复分区）时默认推荐 D:\NexPOS
  if (GetDriveTypeW('D:\') = DRIVE_FIXED) and DirExists('D:\') then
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

    // 拦截直接选择盘符根目录（如 D:\ 或 C:\）
    if (Length(SelectedDir) <= 3) and (Pos(':', SelectedDir) = 2) then
    begin
      MsgBox(
        '请勿直接安装到磁盘根目录（如 D:\），建议选择独立文件夹（如 D:\NexPOS）。',
        mbError, MB_OK);
      Result := False;
      Exit;
    end;

    if IsPathInsideDir(SelectedDir, ExpandConstant('{commonpf}')) or
       IsPathInsideDir(SelectedDir, ExpandConstant('{commonpf32}')) or
       IsPathInsideDir(SelectedDir, ExpandConstant('{win}')) then
    begin
      MsgBox(
        'NexPOS 会在所选根目录下统一存放主程序、数据、备份与日志子目录。' + #13#10 +
        '请勿安装到受系统写保护的目录（如 Program Files 或 Windows）。' + #13#10 +
        '建议安装路径：D:\NexPOS（无 D 盘时可选 C:\NexPOS）。',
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
          '请选择 NexPOS 总根目录（例如 D:\NexPOS），不要直接选择 app 子目录。' + #13#10 +
          '已自动为您修正为：' + ParentDir + #13#10 +
          '请再次点击“下一步”确认。',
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
      'NexPOS 主程序已卸载完成。' + #13#10 + #13#10 +
      '为保护门店营业数据，以下目录仍安全保留在：' + #13#10 +
      RootDir + #13#10 +
      '  · data（数据库与商品图片）' + #13#10 +
      '  · backup（本地备份归档）' + #13#10 +
      '  · logs（运行日志）' + #13#10 + #13#10 +
      '如确认永久放弃全部历史数据，请手动删除上述目录。',
      mbInformation, MB_OK);
  end;
end;

// 严禁添加 [UninstallDelete] 删除 {app}\data、{app}\backup 或 {app}\logs，确保卸载/重装绝不丢失门店业务数据。
