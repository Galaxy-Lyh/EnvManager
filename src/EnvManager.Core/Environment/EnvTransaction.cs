using System;
using System.Collections.Generic;

namespace EnvManager.Core.Environment;

/// <summary>一次写入事务的完整记录:标题、作用域与全部变更(含前后快照)。</summary>
public sealed record EnvTransaction
{
    public required string Id { get; init; }
    public required DateTimeOffset Time { get; init; }
    public required string Title { get; init; }
    public required EnvVarScope Scope { get; init; }
    public required IReadOnlyList<EnvChange> Changes { get; init; }

    /// <summary>若本事务是撤销操作,指向被撤销的事务 Id。</summary>
    public string? UndoOf { get; init; }
}

/// <summary>事务快照存储(用户/系统分开保留,各上限 10)。</summary>
public interface ISnapshotStore
{
    void Save(EnvTransaction tx);

    /// <summary>按时间倒序返回全部事务。</summary>
    IReadOnlyList<EnvTransaction> LoadAll();
}
