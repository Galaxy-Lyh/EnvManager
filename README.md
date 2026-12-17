# EnvManager · 系统环境管理器

Windows 开发环境的一站式管理工具:**环境变量、PATH 体检与编辑、Java/Maven/Node 多版本切换、.NET/VC++/DirectX 运行库、MySQL 服务、全局下载中心**,全部带事务快照,改错了可以一键撤销。

![version](https://img.shields.io/badge/version-1.0.6-blue)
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
| 安装包 | `EnvManager-Setup-1.0.6.exe` | 推荐。安装时自动检测 .NET 10 运行库,缺失则内置安装包静默补装 |
| 便携版 | `EnvManager-Portable-1.0.6.zip` | 解压即用,单文件 `EnvManager.exe` |

> 应用需要管理员权限(读写系统环境变量),启动时会弹出 UAC 确认。
> 发行页附带 `SHA256SUMS.txt`,可自行校验下载文件完整性。

## 使用说明

### 概览

环境状态总览:变量数量、PATH 条目数、待处理问题、当前 Java / Node.js / Maven 版本与最近操作,附常用页快捷入口。

![概览](docs/images/01-overview.png)

### 环境检测

启动后自动扫描 Java / Maven / Node.js / MySQL 等常用工具(按 HOME → PATH → 常见安装目录的顺序定位):

- **已安装但不在 PATH** → 「修复 PATH」按钮,把工具目录加入用户 PATH(走事务,可撤销)
- **未安装** → 「下载安装」按钮,弹出独立对话框:先选大版本系列(如 Java 25 / 21 / 17 / 11 / 8,Node 22 / 20…,Maven 3.9 / 3.8…,Git 2.5x,MySQL 8.4 / 9.x…),再选该系列内的具体版本与下载源(官方 / 国内镜像)→ 自动下载、校验、安装:ZIP 工具解压到 `C:\Program Files\EnvManager\Tools`,完成后默认写入**系统级** HOME 变量与 PATH(可改为用户级,走事务可撤销);Git 用官方安装器静默安装;MySQL 官方 ZIP 解压即用(附服务初始化提示)。下载目录首次弹出系统经典目录树选择(可新建文件夹),之后自动记住;安装包保留不删除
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
- 「下载新版本」弹出与环境检测页相同的独立安装对话框(选大版本 → 小版本 → 下载源,默认写入系统级),不再内嵌一长串版本列表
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

主题、语言、下载安装目录(展示 + 修改位置)、自动更新(启动检查 / 手动检查 / 下载更新包)、诊断(打开日志 / 导出诊断包)、配置导入导出、环境快照。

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
iscc /DMyAppVersion=1.0.6 installer/envmanager.iss
```

## 发版流程

1. 更新 `src/EnvManager.App/EnvManager.App.csproj` 中的 `<Version>`(侧栏、关于页、安装包文件名自动同步)
2. 打包并生成 `SHA256SUMS.txt`
3. `git tag vX.Y.Z && git push origin vX.Y.Z`
4. 创建 GitHub Release,上传安装包、便携版 zip、`SHA256SUMS.txt`

## 更新日志

### v1.0.6

- 🐞 修复打开「下载」页后程序突然崩溃的问题:进度条对只读属性做了双向绑定,列表每次刷新都在 UI 线程抛异常,最终导致程序退出
- ⚡ 下载不再"慢一点就自动失败":低速熔断从"跑 10 秒后 5 秒窗口 <20KB/s"放宽为"跑 60 秒后 30 秒窗口 <2KB/s";此前断流(一个字节都收不到)会永久卡住,现在 60 秒无数据才判定换源;新增**断点续传**——同源中断后保留已下部分,最多续传重试 3 次再换下一镜像,慢网络也能最终下完
- ✨ 版本管理页纳入 Git / MySQL / FFmpeg:与 Java/Maven/Node 一样扫描已装版本,支持添加目录、下载安装、受管版本移除
- ✨ 概览页"当前工具版本"新增 Git / MySQL / FFmpeg 三张卡片,共 6 个工具一目了然

### v1.0.5

- ✨ 侧边栏新增「下载」页:汇总本次运行所有模块(环境检测 / 版本管理 / 运行库 / 自动更新)的下载与安装任务——切页面、关弹窗都不丢进度,每条任务带状态、进度、速度,可取消、可一键打开安装包所在目录;下半区自动扫描下载目录列出历史安装包
- 🐞 运行库页扫描结果(含 dxdiag)进程级缓存 5 分钟:切出页面再回来不再重新卡「正在运行 dxdiag…」,手动「重新检测」才强制刷新

### v1.0.4

- 🐞 修复环境检测页 Maven 永远显示「命令失败」的问题:批处理入口(mvn.cmd 等)调用 cmd.exe 时引号被转义破坏,命令名解析成了带引号的整段路径;现在 Maven / VS Code 等 `.cmd` 工具版本检测全部正常
- 🐞 Maven 检测失败时给出可读原因(JAVA_HOME 未配置/无效),不再甩出批处理报错原文;版本命令现在携带注册表生效环境变量,刚配置完的 JAVA_HOME 无需重启本工具即可生效
- ✨ 环境检测页 Git / MySQL / FFmpeg 支持「下载安装」:Git 走官方安装器静默安装(SHA256 校验),FFmpeg 走 BtbN 官方 ZIP,MySQL 走官方 CDN ZIP(附服务初始化指引)
- ✨ 下载安装对话框新增「写入系统级(所有用户)」开关,默认勾选;版本管理页「下载新版本」改为弹出同款独立对话框,去掉内联版本长列表
- 🎨 设置页自动更新卡片精简说明文字,「检查更新」按钮垂直居中
- 🎨 变量管理页 UI 优化:「添加变量」改实色主按钮,行内图标按钮统一悬停/按下反馈,删除按钮悬停变红

### v1.0.3

- 🐞 修复深色主题下「下载安装」对话框版本列表变白屏、下拉框白底白字看不清的问题(列表 / 下拉 / 滚动条 / 输入框全部主题化,明暗主题一致)
- 🐞 修复点击下载安装后直接提示「取消下载」、设置页「修改位置」弹异常框的问题(文件夹选择框 P/Invoke 编组崩溃)
- ✨ 文件夹选择改为系统经典目录树:可逐级展开子目录、直接输入路径、新建文件夹(此前只能选盘符)
- ✨ 受管工具安装位置从 `%ProgramData%\EnvManager\Tools` 迁移到 `C:\Program Files\EnvManager\Tools`;旧目录已安装的工具仍可扫描、切换与卸载,重新安装一次即迁移到新位置
- ✨ 下载对话框新增「大版本 → 小版本」两级选择(Java 8/11/17/21/25、Node、Maven 系列分组)
- 🐞 Java 版本列表补回 8 / 11 等老 LTS(此前合并截断导致只剩最新几条)
- 🎨 设置页布局整理:下载目录 / 自动更新卡片按钮对齐,卡片补标题说明

### v1.0.2

- 🐞 修复下载完成后哈希校验阻塞 UI 线程导致永久卡死的问题
- ✨ 设置页精简改版;新增主题化文件夹选择对话框

### v1.0.1

- 🐞 修复安装完成页启动报错误代码 740;下载/安装模块全面加固(超时、低速熔断、换源回退)

## License

[MIT](LICENSE)
