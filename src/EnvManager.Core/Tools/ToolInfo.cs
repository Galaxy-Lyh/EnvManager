using System;
using System.Collections.Generic;

namespace EnvManager.Core.Tools;

public enum ToolStatus
{
    /// <summary>PATH 中命中且版本获取成功。</summary>
    Installed,
    /// <summary>找到安装目录(HOME 变量或常见目录),但命令不在 PATH 生效链中。</summary>
    FoundNotOnPath,
    NotInstalled,
    /// <summary>命令存在但执行失败。</summary>
    CommandFailed,
    /// <summary>命令执行超时。</summary>
    Timeout,
}

/// <summary>一个开发工具的检测结果。</summary>
public sealed record ToolInfo
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required ToolStatus Status { get; init; }
    public string? Version { get; init; }
    /// <summary>实际可执行文件路径(PATH 命中或安装目录)。</summary>
    public string? CommandPath { get; init; }
    /// <summary>关联的 HOME 环境变量名(如 JAVA_HOME)。</summary>
    public string? HomeVar { get; init; }
    /// <summary>HOME 变量当前值(未设置为 null)。</summary>
    public string? HomePath { get; init; }
    /// <summary>失败/补充说明(原始输出片段)。</summary>
    public string? Detail { get; init; }
    /// <summary>可本地化的补充说明资源键(如 dtReasonHomeNotOnPath)。</summary>
    public string? DetailKey { get; init; }
}
