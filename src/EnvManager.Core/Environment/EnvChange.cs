namespace EnvManager.Core.Environment;

/// <summary>某变量在某一时刻的完整快照(值 + 类型)。</summary>
public sealed record EnvVarSnapshot(EnvVarKind Kind, string Value);

/// <summary>
/// 一次原子变更:Old 为写入前期望的基线(null 表示预期不存在),
/// New 为目标状态(null 表示删除)。多变量写入按顺序执行,失败时逆序回滚。
/// </summary>
public sealed record EnvChange
{
    public required EnvVarScope Scope { get; init; }
    public required string Name { get; init; }
    public EnvVarSnapshot? Old { get; init; }
    public EnvVarSnapshot? New { get; init; }
}

/// <summary>写入前发现注册表当前值与基线不一致(被外部程序修改)。</summary>
public sealed class EnvConflictException : System.Exception
{
    public EnvChange Change { get; }

    /// <summary>冲突时注册表中的实际值(null 表示变量已不存在)。</summary>
    public EnvVarSnapshot? Live { get; }

    public EnvConflictException(EnvChange change, EnvVarSnapshot? live)
        : base($"环境变量 {change.Name} 已被外部修改,已停止覆盖")
    {
        Change = change;
        Live = live;
    }
}
