using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnvManager.Core.Environment;
using Xunit;

namespace EnvManager.Core.Tests;

public class EnvWriteServiceTests
{
    private sealed class FakeEnv : IEnvironmentRepository, IEnvironmentWriter
    {
        public readonly Dictionary<(EnvVarScope, string), (EnvVarKind Kind, string Value)> Store = new();
        public string? FailOnName;
        public int BroadcastCount;

        public IReadOnlyList<EnvVarEntry> ReadUserVariables(string? sid) => Read(EnvVarScope.User);
        public IReadOnlyList<EnvVarEntry> ReadSystemVariables() => Read(EnvVarScope.System);

        public void SetValue(EnvVarScope scope, string? sid, string name, EnvVarKind kind, string value)
        {
            if (FailOnName == name)
            {
                throw new IOException("模拟写入失败");
            }

            Store[(scope, name)] = (kind, value);
        }

        public void DeleteValue(EnvVarScope scope, string? sid, string name)
        {
            if (FailOnName == name)
            {
                throw new IOException("模拟删除失败");
            }

            if (!Store.Remove((scope, name)))
            {
                throw new InvalidOperationException("不存在");
            }
        }

        public void BroadcastEnvironmentChange() => BroadcastCount++;

        private List<EnvVarEntry> Read(EnvVarScope scope) =>
            Store.Where(kv => kv.Key.Item1 == scope)
                .Select(kv => new EnvVarEntry { Name = kv.Key.Item2, RawValue = kv.Value.Value, Kind = kv.Value.Kind, Scope = scope })
                .ToList();
    }

    private static EnvChange Change(EnvVarScope scope, string name, EnvVarSnapshot? old, EnvVarSnapshot? nu) =>
        new() { Scope = scope, Name = name, Old = old, New = nu };

    [Fact]
    public void Apply_Success_Creates_Updates_Deletes_And_BroadcastsOnce()
    {
        var env = new FakeEnv();
        env.Store[(EnvVarScope.User, "UPD")] = (EnvVarKind.String, "old");
        env.Store[(EnvVarScope.System, "DEL")] = (EnvVarKind.String, "bye");
        var svc = new EnvWriteService(env, env, "S-1");

        svc.Apply(
        [
            Change(EnvVarScope.User, "NEW", null, new(EnvVarKind.ExpandString, "%X%")),
            Change(EnvVarScope.User, "UPD", new(EnvVarKind.String, "old"), new(EnvVarKind.String, "new")),
            Change(EnvVarScope.System, "DEL", new(EnvVarKind.String, "bye"), null),
        ]);

        Assert.Equal((EnvVarKind.ExpandString, "%X%"), env.Store[(EnvVarScope.User, "NEW")]);
        Assert.Equal((EnvVarKind.String, "new"), env.Store[(EnvVarScope.User, "UPD")]);
        Assert.False(env.Store.ContainsKey((EnvVarScope.System, "DEL")));
        Assert.Equal(1, env.BroadcastCount);
    }

    [Fact]
    public void Apply_Conlict_StopsBeforeAnyWrite()
    {
        var env = new FakeEnv();
        env.Store[(EnvVarScope.User, "A")] = (EnvVarKind.String, "external");
        var svc = new EnvWriteService(env, env, "S-1");

        var ex = Assert.Throws<EnvConflictException>(() => svc.Apply(
        [
            Change(EnvVarScope.User, "OK", null, new(EnvVarKind.String, "1")),
            Change(EnvVarScope.User, "A", new(EnvVarKind.String, "baseline"), new(EnvVarKind.String, "mine")),
        ]));

        Assert.Equal("A", ex.Change.Name);
        Assert.Equal("external", ex.Live!.Value);
        Assert.False(env.Store.ContainsKey((EnvVarScope.User, "OK"))); // 预检在任何写入前
        Assert.Equal(0, env.BroadcastCount);
    }

    [Fact]
    public void Apply_FailureOnThirdChange_RollsBackFirstTwoInReverse()
    {
        var env = new FakeEnv();
        env.Store[(EnvVarScope.User, "UPD")] = (EnvVarKind.String, "old");
        var svc = new EnvWriteService(env, env, "S-1");
        env.FailOnName = "BAD";

        var we = Assert.Throws<EnvWriteException>(() => svc.Apply(
        [
            Change(EnvVarScope.User, "UPD", new(EnvVarKind.String, "old"), new(EnvVarKind.String, "new")),
            Change(EnvVarScope.User, "NEW", null, new(EnvVarKind.String, "created")),
            Change(EnvVarScope.User, "BAD", null, new(EnvVarKind.String, "x")),
        ]));
        Assert.Equal("ENV_WRITE_FAILED", we.Code);
        Assert.Equal(2, we.AppliedCount);
        Assert.Equal(0, we.RollbackFailures);
        Assert.IsType<IOException>(we.InnerException);

        // 回滚:UPD 恢复原值,NEW 被删除
        Assert.Equal((EnvVarKind.String, "old"), env.Store[(EnvVarScope.User, "UPD")]);
        Assert.False(env.Store.ContainsKey((EnvVarScope.User, "NEW")));
        Assert.Equal(0, env.BroadcastCount);
    }

    [Fact]
    public void Apply_DeleteConflict_WhenVariableAppearedExternally()
    {
        var env = new FakeEnv();
        env.Store[(EnvVarScope.User, "GHOST")] = (EnvVarKind.String, "someone added");
        var svc = new EnvWriteService(env, env, "S-1");

        // 基线认为不存在,但实际存在 → 冲突
        Assert.Throws<EnvConflictException>(() => svc.Apply(
            [Change(EnvVarScope.User, "GHOST", null, new(EnvVarKind.String, "mine"))]));
    }

    [Fact]
    public void Apply_KindChange_CountsAsConflict()
    {
        var env = new FakeEnv();
        env.Store[(EnvVarScope.User, "T")] = (EnvVarKind.ExpandString, "v");
        var svc = new EnvWriteService(env, env, "S-1");

        // 基线记录为 REG_SZ 但实际是 REG_EXPAND_SZ → 值相同也应视为冲突
        Assert.Throws<EnvConflictException>(() => svc.Apply(
            [Change(EnvVarScope.User, "T", new(EnvVarKind.String, "v"), new(EnvVarKind.String, "w"))]));
    }
}
