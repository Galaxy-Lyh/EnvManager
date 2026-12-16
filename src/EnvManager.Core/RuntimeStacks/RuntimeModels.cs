using System;
using System.Collections.Generic;

namespace EnvManager.Core.RuntimeStacks;

/// <summary>运行库类别(24 章)。</summary>
public enum RuntimeKind
{
    /// <summary>.NET 基础运行时(Microsoft.NETCore.App)。</summary>
    DotNetRuntime,

    /// <summary>.NET Windows 桌面运行时(Microsoft.WindowsDesktop.App)。</summary>
    DotNetDesktop,

    /// <summary>ASP.NET Core 运行时(Microsoft.AspNetCore.App)。</summary>
    AspNetCore,

    /// <summary>.NET SDK。</summary>
    DotNetSdk,

    /// <summary>VC++ 2015-2022 主套件。</summary>
    VCpp,

    /// <summary>VC++ 2005-2013 旧版套件。</summary>
    VCppLegacy,

    /// <summary>DirectX 旧版运行库(D3DX 等)。</summary>
    DirectXLegacy,
}

/// <summary>运行库架构。</summary>
public enum RuntimeArch
{
    X64,
    X86,
}

/// <summary>产品支持阶段(release metadata lifecycle)。</summary>
public enum RuntimeSupportPhase
{
    /// <summary>仍在支持期(LTS/STS)。</summary>
    Supported,

    /// <summary>已终止支持。</summary>
    Eol,

    /// <summary>未知(拿不到元数据)。</summary>
    Unknown,
}

/// <summary>检测状态(24.2 状态机)。</summary>
public enum RuntimeDetectionStatus
{
    /// <summary>已安装且为最新。</summary>
    Installed,

    /// <summary>已安装但落后于官方最新版。</summary>
    UpdateAvailable,

    /// <summary>未安装。</summary>
    NotInstalled,

    /// <summary>官方已终止支持且本机未安装。</summary>
    EndOfSupport,

    /// <summary>无法核实(元数据/签名不可得等)。</summary>
    CannotVerify,
}

/// <summary>一个运行库产品行(检测与目录合并后的展示单元)。</summary>
public sealed record RuntimeProduct
{
    /// <summary>稳定标识,如 "dotnet-desktop-10.0-x64"。</summary>
    public required string Id { get; init; }

    /// <summary>组件级显示名(如 "Microsoft.WindowsDesktop.App 10.0.1"),UI 层再拼友好名称。</summary>
    public required string DisplayName { get; init; }

    /// <summary>目标版本或最高已装补丁版本;无法确定时为 "-"。</summary>
    public required string Version { get; init; }

    public required RuntimeKind Kind { get; init; }
    public required RuntimeArch Architecture { get; init; }

    public RuntimeSupportPhase SupportPhase { get; init; } = RuntimeSupportPhase.Unknown;
    public RuntimeDetectionStatus Status { get; init; } = RuntimeDetectionStatus.NotInstalled;

    /// <summary>本机实际安装版本;未安装为 null。</summary>
    public string? InstalledVersion { get; init; }

    /// <summary>安装位置(shared/sdk 目录);未安装为 null。</summary>
    public string? InstallLocation { get; init; }

    /// <summary>检测证据条目(目录、注册表、命令输出等)。</summary>
    public IReadOnlyList<string> Evidence { get; init; } = [];
}

/// <summary>可下载安装的运行库安装包。</summary>
public sealed record RuntimePackage
{
    /// <summary>对应 <see cref="RuntimeProduct.Id"/>。</summary>
    public required string ProductId { get; init; }

    public required string DisplayName { get; init; }
    public required RuntimeArch Arch { get; init; }
    public required RuntimeKind Kind { get; init; }

    public required string Url { get; init; }
    public required string FileName { get; init; }

    /// <summary>十六进制预期哈希;固定链接类(aka.ms)可为空。</summary>
    public string? ExpectedHashHex { get; init; }

    /// <summary>Base64 预期哈希(release metadata 给的是 SHA512 base64)。</summary>
    public string? ExpectedHashBase64 { get; init; }

    /// <summary>哈希算法:"sha512" / "sha256"。</summary>
    public string HashAlgo { get; init; } = "sha512";

    public long? SizeBytes { get; init; }

    /// <summary>静默安装参数;支持占位符 {log}(日志路径)与 {dir}(自解压目标目录)。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>自解压包:解压后运行的相对 exe(如 "DXSETUP.exe");null 表示直接运行安装包。</summary>
    public string? ExtractThenRun { get; init; }

    /// <summary>内层安装器参数(配合 <see cref="ExtractThenRun"/>,如 DXSETUP 的 "/silent")。</summary>
    public IReadOnlyList<string> InnerArguments { get; init; } = [];

    /// <summary>日志参数格式(如 "/log \"{0}\"");Arguments 已含 {log} 占位符时留空。</summary>
    public string? LogArgFormat { get; init; }
}

/// <summary>安装计划:串行执行的包序列与重启/警告提示。</summary>
public sealed record RuntimeInstallPlan(
    IReadOnlyList<RuntimePackage> Packages,
    bool RequiresReboot,
    string? WarningCode);

/// <summary>单个包的安装操作结果。</summary>
public sealed record RuntimeOperationResult
{
    public required string ProductId { get; init; }

    /// <summary>安装进程退出码;无法启动/超时为 null。</summary>
    public int? ExitCode { get; init; }

    /// <summary>需要重启才生效(退出码 3010)。</summary>
    public bool RequiresReboot { get; init; }

    /// <summary>安装后重新检测确认已装。</summary>
    public bool DetectedAfterInstall { get; init; }

    public string? LogPath { get; init; }

    /// <summary>错误码(界面按码取文案);成功为 null。</summary>
    public string? ErrorCode { get; init; }
}
