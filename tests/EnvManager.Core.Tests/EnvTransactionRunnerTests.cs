using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.Environment;
using Xunit;

namespace EnvManager.Core.Tests;

public class EnvTransactionRunnerTests
{
    private sealed class FakeEnv : IEnvironmentRepository, IEnvironmentWriter
    {
        public readonly Dictionary<(EnvVarScope, string), (EnvVarKind Kind, string Value)> Store = new();

        public IReadOnlyList<EnvVarEntry> ReadUserVariables(string? sid) => Read(EnvVarScope.User);
        public IReadOnlyList<EnvVarEntry> ReadSystemVariables() => Read(EnvVarScope.System);

        public void SetValue(EnvVarScope scope, string? sid, string name, EnvVarKind kind, string value)
            => Store[(scope, name)] = (kind, value);

        public void DeleteValue(EnvVarScope scope, string? sid, string name)
        {
            if (!Store.Remove((scope, name)))
            {
                throw new InvalidOperationException("不存在");
            }
        }

        public void BroadcastEnvironmentChange()
        {
        }

        private List<EnvVarEntry> Read(EnvVarScope scope) =>
            Store.Where(kv => kv.Key.Item1 == scope)
                .Select(kv => new EnvVarEntry { Name = kv.Key.Item2, RawValue = kv.Value.Value, Kind = kv.Value.Kind, Scope = scope })
                .ToList();
    }

    private sealed class MemStore : ISnapshotStore
    {
        public readonly List<EnvTransaction> All = [];
        public void Save(EnvTransaction tx) => All.Add(tx);
        public IReadOnlyList<EnvTransaction> LoadAll() => All.OrderByDescending(t => t.Time).ToList();
    }

    [Fact]
    public void Execute_SavesTransaction()
    {
        var env = new FakeEnv();
        var store = new MemStore();
        var runner = new EnvTransactionRunner(env, env, store, "S-1");

        var tx = runner.Execute("新建变量 A", [
            new EnvChange { Scope = EnvVarScope.User, Name = "A", Old = null, New = new(EnvVarKind.String, "1") },
        ]);

        Assert.Single(store.All);
        Assert.Equal("新建变量 A", tx.Title);
        Assert.Null(tx.UndoOf);
    }

    [Fact]
    public void Undo_RestoresPreviousState_AndRecordsUndoTx()
    {
        var env = new FakeEnv();
        env.Store[(EnvVarScope.User, "A")] = (EnvVarKind.String, "old");
        var store = new MemStore();
        var runner = new EnvTransactionRunner(env, env, store, "S-1");

        var tx = runner.Execute("修改变量 A", [
            new EnvChange { Scope = EnvVarScope.User, Name = "A", Old = new(EnvVarKind.String, "old"), New = new(EnvVarKind.String, "new") },
        ]);
        Assert.Equal("new", env.Store[(EnvVarScope.User, "A")].Value);

        Assert.True(runner.CanUndo(tx));
        var undo = runner.Undo(tx);

        Assert.Equal((EnvVarKind.String, "old"), env.Store[(EnvVarScope.User, "A")]);
        Assert.Equal(tx.Id, undo.UndoOf);
        Assert.Equal(2, store.All.Count);
    }

    [Fact]
    public void Undo_BlockedByExternalChange()
    {
        var env = new FakeEnv();
        var store = new MemStore();
        var runner = new EnvTransactionRunner(env, env, store, "S-1");

        var tx = runner.Execute("新建变量 B", [
            new EnvChange { Scope = EnvVarScope.User, Name = "B", Old = null, New = new(EnvVarKind.String, "mine") },
        ]);

        // 外部程序把 B 改掉了
        env.Store[(EnvVarScope.User, "B")] = (EnvVarKind.String, "external");

        Assert.False(runner.CanUndo(tx));
        Assert.Equal(["B"], runner.FindUndoConflicts(tx).ToArray());
        Assert.Throws<EnvConflictException>(() => runner.Undo(tx));
        // 撤销事务未被记录
        Assert.Single(store.All);
    }

    [Fact]
    public void Undo_DeleteTransaction_RecreatesVariable()
    {
        var env = new FakeEnv();
        env.Store[(EnvVarScope.User, "C")] = (EnvVarKind.ExpandString, "%X%");
        var store = new MemStore();
        var runner = new EnvTransactionRunner(env, env, store, "S-1");

        var tx = runner.Execute("删除变量 C", [
            new EnvChange { Scope = EnvVarScope.User, Name = "C", Old = new(EnvVarKind.ExpandString, "%X%"), New = null },
        ]);
        Assert.False(env.Store.ContainsKey((EnvVarScope.User, "C")));

        runner.Undo(tx);
        Assert.Equal((EnvVarKind.ExpandString, "%X%"), env.Store[(EnvVarScope.User, "C")]);
    }
}
