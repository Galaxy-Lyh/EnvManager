using System;
using System.Collections.Generic;
using System.Linq;

namespace EnvManager.Core.Environment;

/// <summary>
/// 环境变量写入编排(纯逻辑,便于单测):
/// 1. 应用前对每个变更做冲突预检(当前值必须等于基线 Old);
/// 2. 顺序执行,任一步失败则把已执行的变更逆序回滚;
/// 3. 全部成功后广播一次环境变更。
/// </summary>
public sealed class EnvWriteService
{
    private readonly IEnvironmentRepository _repository;
    private readonly IEnvironmentWriter _writer;
    private readonly string? _userSid;

    public EnvWriteService(IEnvironmentRepository repository, IEnvironmentWriter writer, string? userSid)
    {
        _repository = repository;
        _writer = writer;
        _userSid = userSid;
    }

    public void Apply(IReadOnlyList<EnvChange> changes)
    {
        // 预检:全部冲突检查在任何写入之前完成
        foreach (var c in changes)
        {
            var live = ReadSnapshot(c.Scope, c.Name);
            if (!SnapshotEquals(live, c.Old))
            {
                throw new EnvConflictException(c, live);
            }
        }

        var applied = new List<EnvChange>();
        try
        {
            foreach (var c in changes)
            {
                if (c.New is null)
                {
                    _writer.DeleteValue(c.Scope, SidFor(c.Scope), c.Name);
                }
                else
                {
                    _writer.SetValue(c.Scope, SidFor(c.Scope), c.Name, c.New.Kind, c.New.Value);
                }

                applied.Add(c);
            }
        }
        catch (Exception ex)
        {
            // 逆序回滚已完成的变更
            var rollbackFailures = 0;
            for (var i = applied.Count - 1; i >= 0; i--)
            {
                var c = applied[i];
                try
                {
                    if (c.Old is null)
                    {
                        _writer.DeleteValue(c.Scope, SidFor(c.Scope), c.Name);
                    }
                    else
                    {
                        _writer.SetValue(c.Scope, SidFor(c.Scope), c.Name, c.Old.Kind, c.Old.Value);
                    }
                }
                catch (Exception rollbackEx)
                {
                    // 回滚失败不掩盖原始异常,交由上层记录并提示
                    rollbackFailures++;
                    System.Diagnostics.Debug.WriteLine($"回滚 {c.Name} 失败: {rollbackEx.Message}");
                }
            }

            var code = ex is UnauthorizedAccessException or System.Security.SecurityException
                ? "ENV_WRITE_ACCESS_DENIED"
                : "ENV_WRITE_FAILED";
            throw new EnvWriteException(code, ex.Message, applied.Count, rollbackFailures, ex);
        }

        _writer.BroadcastEnvironmentChange();
    }

    private EnvVarSnapshot? ReadSnapshot(EnvVarScope scope, string name)
    {
        IReadOnlyList<EnvVarEntry> entries = scope == EnvVarScope.User
            ? _repository.ReadUserVariables(_userSid)
            : _repository.ReadSystemVariables();

        // 注册表值名本身大小写不敏感:用 OrdinalIgnoreCase 匹配,避免 "PATH"/"Path" 差异误报冲突
        var e = entries.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        return e is null ? null : new EnvVarSnapshot(e.Kind, e.RawValue);
    }

    private string? SidFor(EnvVarScope scope) => scope == EnvVarScope.User ? _userSid : null;

    private static bool SnapshotEquals(EnvVarSnapshot? a, EnvVarSnapshot? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return a.Kind == b.Kind && a.Value == b.Value;
    }
}
