using System;
using System.Collections.Generic;
using EnvManager.Core.Tools;

namespace EnvManager.Core.RuntimeStacks;

/// <summary>VC++ 卸载注册表条目(Windows 层扫描后传入 Core,Core 不引用注册表)。</summary>
public sealed record VCppUninstallEntry(
    string DisplayName,
    string? DisplayVersion,
    RuntimeArch Arch,
    string? ProductCode);

/// <summary>运行库检测上下文(24 章):纯本地检测所需的环境快照与探测委托。</summary>
public sealed class RuntimeDetectionContext
{
    public required IFileSystemProbe Fs { get; init; }
    public required IProcessRunner Runner { get; init; }

    /// <summary>64 位 dotnet 根目录(如 C:\Program Files\dotnet)。</summary>
    public required string DotnetRootX64 { get; init; }

    /// <summary>32 位 dotnet 根目录(如 C:\Program Files (x86)\dotnet);不存在为 null。</summary>
    public string? DotnetRootX86 { get; init; }

    /// <summary>64 位系统目录(如 C:\Windows\System32)。</summary>
    public required string System32 { get; init; }

    /// <summary>32 位兼容系统目录(如 C:\Windows\SysWOW64);不存在为 null。</summary>
    public string? SysWow64 { get; init; }

    /// <summary>注册表卸载项探测(Windows 层实现;未设置时跳过该来源)。</summary>
    public Func<IReadOnlyList<VCppUninstallEntry>>? VcUninstallProbe { get; init; }

    /// <summary>文件完整路径 → 产品版本;未设置或拿不到返回 null。</summary>
    public Func<string, string?>? FileVersionProbe { get; init; }

    /// <summary>辅助命令(dotnet --list-runtimes 等)超时。</summary>
    public const int RunTimeoutMs = 8000;
}
