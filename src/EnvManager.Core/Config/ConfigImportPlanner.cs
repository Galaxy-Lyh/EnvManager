using System;
using System.Collections.Generic;
using EnvManager.Core.Environment;

namespace EnvManager.Core.Config;

/// <summary>导入时遇到同名变量已存在且值不同的处理策略。</summary>
public enum ImportStrategy
{
    /// <summary>跳过已存在的变量,只新建缺失项。</summary>
    Skip,

    /// <summary>用文档值覆盖已存在的变量。</summary>
    Overwrite,

    /// <summary>Path 变量按条目合并(其余变量按覆盖处理)。</summary>
    PathMerge,

    /// <summary>仅生成差异草稿,不产出任何写入变更。</summary>
    Draft,
}

/// <summary>单个变量的导入动作。</summary>
public enum ImportAction
{
    Create,
    Update,
    PathMerge,
    NoChange,
    Skipped,
}

/// <summary>导入计划中的一项。</summary>
public sealed record ImportPlanItem
{
    public required EnvVarEntry Doc { get; init; }

    /// <summary>注册表当前值(null 表示尚不存在)。</summary>
    public EnvVarSnapshot? Live { get; init; }

    public required ImportAction Action { get; init; }

    /// <summary>将要写入的目标值(PathMerge 时为合并结果);不写入时为 null。</summary>
    public string? TargetValue { get; init; }

    /// <summary>需要执行的变更;无需写入时为 null。</summary>
    public EnvChange? Change { get; init; }
}

/// <summary>把文档变量与当前注册表状态比对,按策略产出变更列表。</summary>
public static class ConfigImportPlanner
{
    public static List<ImportPlanItem> Plan(
        IReadOnlyList<EnvVarEntry> docVars,
        IReadOnlyList<EnvVarEntry> liveVars,
        ImportStrategy strategy)
    {
        var liveMap = new Dictionary<(EnvVarScope, string), EnvVarEntry>();
        foreach (var l in liveVars)
        {
            liveMap[(l.Scope, l.Name.ToUpperInvariant())] = l;
        }

        var plan = new List<ImportPlanItem>(docVars.Count);
        foreach (var d in docVars)
        {
            liveMap.TryGetValue((d.Scope, d.Name.ToUpperInvariant()), out var live);
            if (live is null)
            {
                plan.Add(new ImportPlanItem
                {
                    Doc = d,
                    Live = null,
                    Action = ImportAction.Create,
                    TargetValue = d.RawValue,
                    Change = new EnvChange
                    {
                        Scope = d.Scope,
                        Name = d.Name,
                        Old = null,
                        New = new EnvVarSnapshot(d.Kind, d.RawValue),
                    },
                });
                continue;
            }

            var liveSnap = new EnvVarSnapshot(live.Kind, live.RawValue);
            if (live.Kind == d.Kind
                && string.Equals(live.RawValue, d.RawValue, StringComparison.Ordinal))
            {
                plan.Add(new ImportPlanItem
                {
                    Doc = d,
                    Live = liveSnap,
                    Action = ImportAction.NoChange,
                });
                continue;
            }

            if (strategy == ImportStrategy.Skip)
            {
                plan.Add(new ImportPlanItem
                {
                    Doc = d,
                    Live = liveSnap,
                    Action = ImportAction.Skipped,
                });
                continue;
            }

            if (strategy == ImportStrategy.PathMerge
                && string.Equals(d.Name, "Path", StringComparison.OrdinalIgnoreCase)
                && d.Kind is EnvVarKind.String or EnvVarKind.ExpandString)
            {
                var merged = ConfigDocument.MergePathEntries(live.RawValue, d.RawValue);
                if (string.Equals(merged, live.RawValue, StringComparison.Ordinal))
                {
                    plan.Add(new ImportPlanItem
                    {
                        Doc = d,
                        Live = liveSnap,
                        Action = ImportAction.NoChange,
                    });
                    continue;
                }

                plan.Add(new ImportPlanItem
                {
                    Doc = d,
                    Live = liveSnap,
                    Action = ImportAction.PathMerge,
                    TargetValue = merged,
                    Change = new EnvChange
                    {
                        Scope = d.Scope,
                        Name = live.Name,
                        Old = liveSnap,
                        New = new EnvVarSnapshot(live.Kind, merged),
                    },
                });
                continue;
            }

            plan.Add(new ImportPlanItem
            {
                Doc = d,
                Live = liveSnap,
                Action = ImportAction.Update,
                TargetValue = d.RawValue,
                Change = new EnvChange
                {
                    Scope = d.Scope,
                    Name = live.Name,
                    Old = liveSnap,
                    New = new EnvVarSnapshot(d.Kind, d.RawValue),
                },
            });
        }

        return plan;
    }
}
