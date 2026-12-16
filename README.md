# EnvManager · 系统环境管理器

Windows 开发环境的一站式管理工具:**环境变量、PATH 体检与编辑、Java/Maven/Node 多版本切换、.NET/VC++/DirectX 运行库、MySQL 服务**,全部带事务快照,改错了可以一键撤销。

![version](https://img.shields.io/badge/version-1.0.0-blue)
![platform](https://img.shields.io/badge/platform-Windows%20x64-0078D4)
![dotnet](https://img.shields.io/badge/.NET-10-512BD4)
![license](https://img.shields.io/badge/license-MIT-green)

[**📥 下载最新发行版**](https://github.com/Galaxy-Lyh/EnvManager/releases/latest)

## 特性一览

- 🧬 **事务式修改**:每次写入前自动快照,历史页一键撤销,不怕把环境改崩
- 🩺 **PATH 体检**:失效目录 / 重复 / 相对路径 / 引号包裹 / 变量无法展开等问题一次看全,支持智能清理
- 🛟 **系统 PATH 兜底**:检测系统 PATH 中丢失的 Windows 标准目录(system32 等),一键恢复
- 📦 **页内下载安装**:环境检测发现未安装的 Java / Maven / Node,直接选版本、选镜像(官方源/国内镜像)下载安装,装完自动配好 HOME 和 PATH
- 🔁 **多版本切换**:扫描机器上已装的多个版本,切换 = HOME + PATH 最小变更,支持用户级 / 系统级
- ⚙️ **运行库管家**:检测 .NET、VC++ 运行库、DirectX 状态,一键静默安装,国内镜像加速
- 🗄️ **MySQL 服务**:查看 / 启动 / 停止 / 重启 MySQL Windows 服务
- 📤 **导入导出**:环境变量导出为 JSON 备份,支持合并 / 覆盖策略导入
- 🔄 **自动更新**:从 GitHub Releases 检查新版本(每天最多一次,SHA256 校验)
- 🌗 深色 / 浅色主题,中 / 英文界面即时切换

## 安装

| 版本 | 文件 | 说明 |
|------|------|------|
| 安装包 | `EnvManager-Setup-1.0.0.exe` | 推荐。安装时自动检测 .NET 10 运行库,缺失则内置安装包静默补装 |
| 便携版 | `EnvManager-Portable-1.0.0.zip` | 解压即用,单文件 `EnvManager.exe` |

> 应用需要管理员权限(读写系统环境变量),启动时会弹出 UAC 确认。
> 发行页附带 `SHA256SUMS.txt`,可自行校验下载文件完整性。

## 使用说明

### 概览

环境状态总览:变量数量、PATH 条目数、待处理问题、当前 Java / Node.js / Maven 版本与最近操作,附常用页快捷入口。

![概览](docs/images/01-overview.png)

### 环境检测

启动后自动扫描 Java / Maven / Node.js / MySQL 等常用工具(按 HOME → PATH → 常见安装目录的顺序定位):

- **已安装但不在 PATH** → 「修复 PATH」按钮,把工具目录加入用户 PATH(走事务,可撤销)
- **未安装** → 「下载安装」按钮,弹出对话框:选版本、选下载源(官方 / 国内镜像)→ 自动下载、校验、解压安装,完成后自动设置 `JAVA_HOME` / `MAVEN_HOME` / 等 HOME 变量并加入用户 PATH。下载目录首次询问一次,之后自动记住;安装包保留不删除
- 下方同时列出 MySQL 相关 Windows 服务,可直接启动 / 停止 / 重启

![环境检测](docs/images/02-detect.png)

### 变量管理

用户 / 系统两个作用域的环境变量增删改查,支持收藏、搜索、类型(字符串 / ExpandString)编辑。所有修改走事务,自动备份旧值。

![变量管理](docs/images/03-variables.png)

### Path 管理

比 Windows 自带编辑器好用的核心页:

1. **先诊断**:逐条体检(失效 / 重复 / 相对路径 / 变量未解析 / 引号包裹 / 无法验证),「只看问题」一键过滤
2. **再编辑**:草稿模式增删、排序、行内编辑,支持原始多行文本批量粘贴;保存前显示完整差异预览
3. **兜底**:系统 PATH 缺少 Windows 标准目录时顶部黄色警告,「一键恢复系统目录」
4. **命令优先级**:输入命令名(如 `java`),分析它实际会命中 PATH 里哪个目录、被谁遮蔽

![Path 管理](docs/images/04-path.png)

### 版本管理

机器上装了多个 Java / Maven / Node 时的切换中心:

- 扫描所有已安装版本,标出「使用中」与 HOME 指向
- 「切换到此版本」= HOME + PATH 最小变更事务,可选用户级 / 系统级,自动清理旧版本目录残留
- 「下载新版本」用于安装额外版本(下载源可选国内镜像);日常安装推荐直接在环境检测页完成
- 手动添加任意安装目录;本工具安装的受管版本可在此移除

![版本管理](docs/images/05-versions.png)

### 运行库

检测 .NET(Desktop / Runtime / ASP.NET Core / SDK 各版本线)、VC++ 运行库、DirectX:

- 落后 / 未安装的一键静默安装,支持勾选批量装
- 元数据来自微软官方 release 源,国内镜像优先 + 官方回退
- 附 dxdiag 显卡 / DirectX 诊断卡

![运行库](docs/images/06-runtime.png)

### 操作历史

所有环境变量修改的事务记录,每条可展开查看变量级差异,支持一键撤销(撤销本身也有记录,可再撤销)。

![操作历史](docs/images/07-history.png)

### 设置

主题、语言、下载目录、下载镜像、日志级别、自动更新(GitHub 仓库 + 更新通道 + 启动检查开关)。

![设置](docs/images/08-settings.png)

## 数据与隐私

- 设置保存于 `%LOCALAPPDATA%\EnvManager\settings.json`
- 运行日志:`C:\ProgramData\EnvManager\logs\`(不记录环境变量值)
- 修改审计:`C:\ProgramData\EnvManager\audit\`(仅记录变量名)
- 除检查更新与下载工具外,所有数据只在本机读写注册表,不上传任何环境信息

## 从源码构建

```bash
# 需要 .NET 10 SDK;UI 测试需要管理员终端
dotnet build EnvManager.sln
dotnet test tests/EnvManager.Core.Tests

# 产出安装版 + 便携版到 publish/
powershell -File scripts/publish.ps1

# 生成安装包(需 Inno Setup 6)
iscc /DMyAppVersion=1.0.0 installer/envmanager.iss
```

## 发版流程

1. 更新 `src/EnvManager.App/EnvManager.App.csproj` 中的 `<Version>`(侧栏、关于页、安装包文件名自动同步)
2. 打包并生成 `SHA256SUMS.txt`
3. `git tag vX.Y.Z && git push origin vX.Y.Z`
4. 创建 GitHub Release,上传安装包、便携版 zip、`SHA256SUMS.txt`

## License

[MIT](LICENSE)
