using System;
using System.Collections.Generic;

namespace EnvManager.Core.Services;

public enum ServiceState
{
    Running,
    Stopped,
    Paused,
    /// <summary>启动/停止请求已发出但超时未落定。</summary>
    Pending,
    NotFound,
    Unknown,
}

public enum ServiceStartType
{
    Boot,
    System,
    Automatic,
    Manual,
    Disabled,
    Unknown,
}

/// <summary>一个 MySQL Windows 服务的快照信息。</summary>
public sealed record WindowsServiceInfo
{
    public required string Name { get; init; }
    public required string DisplayName { get; init; }
    public required ServiceState State { get; init; }
    public required ServiceStartType StartType { get; init; }
}

/// <summary>Windows 服务管理抽象(仅服务控制,绝不结束进程、不执行 SQL)。</summary>
public interface IWindowsServiceManager
{
    IReadOnlyList<WindowsServiceInfo> ListMySqlServices();
    ServiceState GetState(string name);
    /// <summary>返回等待后的最终状态;超时返回 Pending,不重复发命令。</summary>
    ServiceState Start(string name, int timeoutMs);
    ServiceState Stop(string name, int timeoutMs);
    ServiceState Restart(string name, int timeoutMs);
}

public static class MySqlServiceFilter
{
    /// <summary>服务名或显示名以 MySQL 开头才算(MariaDB 不默认当作 MySQL)。</summary>
    public static bool IsMySql(string name, string displayName) =>
        name.StartsWith("MySQL", StringComparison.OrdinalIgnoreCase)
        || displayName.StartsWith("MySQL", StringComparison.OrdinalIgnoreCase);
}
