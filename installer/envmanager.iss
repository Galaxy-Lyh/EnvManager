; EnvManager 安装包脚本(Inno Setup 6)
; 先运行 scripts\publish.ps1 生成 ..\publish\install,再执行:
;   iscc /DMyAppVersion=1.0.0 installer\envmanager.iss   (不传则默认 0.1.0)
; 产物: ..\dist\EnvManager-Setup-<版本>.exe

#define MyAppName "EnvManager"
#define MyAppNameCN "系统环境管理器"
#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif
#define MyAppPublisher "EnvManager"
#define MyAppExeName "EnvManager.exe"
; 内置 .NET 10 桌面运行时安装器(缺失时自动静默安装;版本更新时替换 redist 下文件并改这里)
#define DotNetRedistExe "windowsdesktop-runtime-10.0.16-win-x64.exe"

[Setup]
AppId={{7E2A4C31-9D5B-4F8E-A6C0-5B3D1F9E7A42}
AppName={code:GetAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename={#MyAppName}-Setup-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\src\EnvManager.App\EnvManager.ico
DisableWelcomePage=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\install\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; 仅在目标机缺少 .NET 10 桌面运行时时才解包到临时目录(已装则不落盘,省时间)
Source: "redist\{#DotNetRedistExe}"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: DotNet10Missing

[Icons]
Name: "{group}\{code:GetAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{code:GetAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{code:GetAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; shellexec:应用 manifest 为 requireAdministrator,必须走 ShellExecuteEx 按清单自动提权,
; 否则 CreateProcess 直接启动会报"错误代码 740(请求的操作需要提升)"
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{code:GetAppName}}"; Flags: nowait postinstall skipifsilent shellexec

[Code]
// 应用显示名随向导语言切换:中文向导=系统环境管理器,英文向导=EnvManager
function GetAppName(Param: String): String;
begin
  if ActiveLanguage = 'chinesesimplified' then
    Result := '{#MyAppNameCN}'
  else
    Result := '{#MyAppName}';
end;
// 16.1:检测 .NET 10 Desktop Runtime,缺失时给出官方下载指引(不静默崩溃)
function DotNetDesktopRuntimeInstalled: Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  // x64 与 x86 视图都查一遍;值名形如 "10.0.x"
  if not RegGetValueNames(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
    Exit;
  for I := 0 to GetArrayLength(Names) - 1 do
    if Copy(Names[I], 1, 3) = '10.' then
    begin
      Result := True;
      Exit;
    end;
end;

// [Files] Check:仅当系统缺 .NET 10 时才把内置运行时安装器解到临时目录
function DotNet10Missing: Boolean;
begin
  Result := not DotNetDesktopRuntimeInstalled;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ErrorCode: Integer;
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    if not DotNetDesktopRuntimeInstalled then
    begin
      // 内置运行时安装器:自动静默安装,用户无感
      if ActiveLanguage = 'chinesesimplified' then
        WizardForm.StatusLabel.Caption := '正在安装 .NET 10 桌面运行时,请稍候...'
      else
        WizardForm.StatusLabel.Caption := 'Installing .NET 10 Desktop Runtime, please wait...';
      if not Exec(ExpandConstant('{tmp}\{#DotNetRedistExe}'), '/install /quiet /norestart', '',
        SW_HIDE, ewWaitUntilTerminated, ResultCode) then
        ResultCode := -1;
      if ResultCode <> 0 then
      begin
        // 静默安装失败才回退:引导手动下载
        if ActiveLanguage = 'chinesesimplified' then
        begin
          if MsgBox('自动安装 .NET 10 桌面运行时失败(退出码 ' + IntToStr(ResultCode) + ')。' + #13#10 + #13#10 +
            '请前往微软官网下载并安装 "Desktop Runtime x64"(10.x),然后重新启动本软件。' + #13#10 + #13#10 +
            '是否现在打开下载页面?', mbConfirmation, MB_YESNO) = IDYES then
            ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOW, ewNoWait, ErrorCode);
        end
        else
        begin
          if MsgBox('Failed to install .NET 10 Desktop Runtime automatically (exit code ' + IntToStr(ResultCode) + ').' + #13#10 + #13#10 +
            'Please download and install "Desktop Runtime x64" (10.x) from Microsoft, then restart the app.' + #13#10 + #13#10 +
            'Open the download page now?', mbConfirmation, MB_YESNO) = IDYES then
            ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOW, ewNoWait, ErrorCode);
        end;
      end;
    end;
  end;
end;

// 卸载:默认保留用户数据;仅当用户明确确认时才清理配置/快照/受管工具(16.2)
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if MsgBox(
      '程序已卸载。是否同时删除以下用户数据?' + #13#10 + #13#10 +
      '  - %APPDATA% / %LOCALAPPDATA%\EnvManager(设置与快照)' + #13#10 +
      '  - %ProgramData%\EnvManager(日志、快照、审计与受管工具)' + #13#10 + #13#10 +
      '选择"否"将保留全部数据,以便下次安装继续使用。',
      mbConfirmation, MB_YESNO) = IDYES then
    begin
      DelTree(ExpandConstant('{userappdata}\EnvManager'), True, True, True);
      DelTree(ExpandConstant('{userlocalappdata}\EnvManager'), True, True, True);
      DelTree(ExpandConstant('{commonappdata}\EnvManager'), True, True, True);
    end;
  end;
end;
