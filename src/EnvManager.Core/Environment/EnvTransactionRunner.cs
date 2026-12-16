using System;
using System.Collections.Generic;
using System.Linq;

namespace EnvManager.Core.Environment;

/// <summary>
/// 把“写入 + 记录事务快照 + 撤销”串起来的编排器。
/// 撤销本身也是一次写入,会生成新事务(UndoOf 指向原事务)。
/// </summary>
public sealed class EnvTransactionRunner
{
    private readonly IEnvironmentRepository _repository;
    private readonly EnvWriteService _writeService;
    private readonly ISnapshotStore _store;
    private readonly string? _userSid;

    public EnvTransactionRunner(
        IEnvironmentRepository repository,
        IEnvironmentWriter writer,
        ISnapshotStore store,
        string? userSid)
    {
        _repository = repository;
        _writeService = new EnvWriteService(repository, writer, userSid);
        _store = store;
        _userSid = userSid;
    }

    /// <summary>事务历史(供历史页面读取)。</summary>
    public ISnapshotStore Store => _store;

    /// <summary>执行一次写入并保存事务。冲突/失败时由 EnvWriteService 预检与回滚保证不留副作用。</summary>
    public EnvTransaction Execute(string title, IReadOnlyList<EnvChange> changes)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var names = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(changes, c => c.Name));
        try
        {
            _writeService.Apply(changes);
        }
        catch (EnvConflictException)
        {
            AuditLog.Write("(none)", ScopeName(changes), title, "conflict", sw.ElapsedMilliseconds, names);
            throw;
        }
        catch (EnvWriteException we)
        {
            AuditLog.Write("(none)", ScopeName(changes), title,
                we.RollbackFailures == 0 ? "failed_rolled_back" : $"failed_rollback_errors_{we.RollbackFailures}",
                sw.ElapsedMilliseconds, names);
            throw;
        }

        var tx = new EnvTransaction
        {
            Id = Guid.NewGuid().ToString("N"),
            Time = DateTimeOffset.Now,
            Title = title,
            Scope = changes[0].Scope,
            Changes = changes.ToList(),
        };
        _store.Save(tx);
        AuditLog.Write(tx.Id, ScopeName(changes), title, "success", sw.ElapsedMilliseconds, names);
        return tx;
    }

    private static string ScopeName(IReadOnlyList<EnvChange> changes) =>
        changes.Count > 0 && changes[0].Scope == EnvVarScope.System ? "system" : "user";

    /// <summary>撤销可用性检查:每个变量的当前值必须仍等于事务中的目标值。</summary>
    public IReadOnlyList<string> FindUndoConflicts(EnvTransaction tx)
    {
        var conflicts = new List<string>();
        foreach (var c in tx.Changes)
        {
            var live = ReadSnapshot(c.Scope, c.Name);
            if (!SnapshotEquals(live, c.New))
            {
                conflicts.Add(c.Name);
            }
        }

        return conflicts;
    }

    public bool CanUndo(EnvTransaction tx) => FindUndoConflicts(tx).Count == 0;

    /// <summary>撤销:反向变更走同一套冲突预检 + 回滚 + 广播,并记录撤销事务。</summary>
    public EnvTransaction Undo(EnvTransaction tx)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var inverse = tx.Changes
            .Select(c => c with { Old = c.New, New = c.Old })
            .ToList();
        var names = inverse.Select(c => c.Name).ToList();
        try
        {
            _writeService.Apply(inverse);
        }
        catch (EnvConflictException)
        {
            AuditLog.Write("(none)", tx.Scope == EnvVarScope.System ? "system" : "user",
                "undo:" + tx.Title, "conflict", sw.ElapsedMilliseconds, names);
            throw;
        }
        catch (EnvWriteException we)
        {
            AuditLog.Write("(none)", tx.Scope == EnvVarScope.System ? "system" : "user",
                "undo:" + tx.Title,
                we.RollbackFailures == 0 ? "failed_rolled_back" : $"failed_rollback_errors_{we.RollbackFailures}",
                sw.ElapsedMilliseconds, names);
            throw;
        }

        var undoTx = new EnvTransaction
        {
            Id = Guid.NewGuid().ToString("N"),
            Time = DateTimeOffset.Now,
            Title = tx.Title, // 界面按 UndoOf 渲染“撤销:xxx”
            Scope = tx.Scope,
            Changes = inverse,
            UndoOf = tx.Id,
        };
        _store.Save(undoTx);
        AuditLog.Write(undoTx.Id, tx.Scope == EnvVarScope.System ? "system" : "user",
            "undo:" + tx.Title, "success", sw.ElapsedMilliseconds, names);
        return undoTx;
    }

    private EnvVarSnapshot? ReadSnapshot(EnvVarScope scope, string name)
    {
        var entries = scope == EnvVarScope.User
            ? _repository.ReadUserVariables(_userSid)
            : _repository.ReadSystemVariables();
        var e = entries.FirstOrDefault(x => x.Name == name);
        return e is null ? null : new EnvVarSnapshot(e.Kind, e.RawValue);
    }

    private static bool SnapshotEquals(EnvVarSnapshot? a, EnvVarSnapshot? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return a.Kind == b.Kind && a.Value == b.Value;
    }
}
