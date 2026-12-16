using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.Environment;

namespace EnvManager.Core.Tools;

/// <summary>版本切换的最小变更计划(作用域:HOME + PATH,支持 User / Machine)。</summary>
public sealed record SwitchPlan
{
    public required ToolSpec Spec { get; init; }
    public required string TargetRoot { get; init; }
    public EnvVarScope Scope { get; init; } = EnvVarScope.User;
    /// <summary>目标作用域 HOME 原值(null=未设置)。</summary>
    public string? HomeOld { get; init; }
    public required string TargetHome { get; init; }
    /// <summary>作用域 PATH 原快照;变量不存在时为 null(冲突预检要求)。</summary>
    public required EnvVarSnapshot? PathOld { get; init; }
    public required EnvVarSnapshot PathNew { get; init; }
    public required IReadOnlyList<string> RemovedDirs { get; init; }
    public required IReadOnlyList<string> AddedDirs { get; init; }
    public bool HomeChanged { get; init; }
    public bool PathChanged { get; init; }

    public IReadOnlyList<EnvChange> ToChanges()
    {
        var list = new List<EnvChange>();
        if (HomeChanged)
        {
            list.Add(new EnvChange
            {
                Scope = Scope,
                Name = Spec.HomeVar,
                Old = HomeOld is null ? null : new EnvVarSnapshot(EnvVarKind.String, HomeOld),
                New = new EnvVarSnapshot(EnvVarKind.String, TargetHome),
            });
        }

        if (PathChanged)
        {
            list.Add(new EnvChange
            {
                Scope = Scope,
                Name = "Path",
                Old = PathOld,
                New = PathNew,
            });
        }

        return list;
    }
}

/// <summary>
/// 生成切换计划:HOME 指向目标根目录;作用域 PATH 中仅移除“本次扫描发现的其它版本”的 bin 目录,
/// 目标 bin 目录不存在时插到最前。未发现的目录一律不动,保证最小变更。
/// </summary>
public static class SwitchPlanner
{
    public static SwitchPlan? Plan(
        ToolSpec spec,
        string targetRoot,
        IReadOnlyList<string> allRoots,
        IReadOnlyList<string> userPathEntries,
        EnvVarKind pathKind,
        string? pathRawValue,
        string? userHomeOld,
        Func<string, string?> mergedLookup,
        EnvVarScope scope = EnvVarScope.User)
    {
        var targetNorm = PathParser.NormalizeForCompare(targetRoot);
        var otherBins = allRoots
            .Where(r => PathParser.NormalizeForCompare(r) != targetNorm)
            .Select(r => PathParser.NormalizeForCompare(spec.BinDir(r)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var keep = new List<string>();
        var removed = new List<string>();
        foreach (var entry in userPathEntries)
        {
            var exp = PathParser.Expand(entry, mergedLookup);
            if (exp.FullyExpanded && otherBins.Contains(PathParser.NormalizeForCompare(exp.Value)))
            {
                removed.Add(entry);
                continue;
            }

            keep.Add(entry);
        }

        var added = new List<string>();
        var targetBin = spec.BinDir(targetRoot);
        var targetBinNorm = PathParser.NormalizeForCompare(targetBin);
        if (!keep.Any(e => PathParser.NormalizeForCompare(
                PathParser.Expand(e, mergedLookup).Value) == targetBinNorm))
        {
            keep.Insert(0, targetBin);
            added.Add(targetBin);
        }

        var newRaw = PathParser.Join(keep);
        var homeChanged = !string.Equals(userHomeOld?.Trim().Trim('"').TrimEnd('\\'),
            targetRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        var pathChanged = !string.Equals(newRaw, pathRawValue ?? "", StringComparison.Ordinal);
        if (!homeChanged && !pathChanged)
        {
            return null;
        }

        return new SwitchPlan
        {
            Spec = spec,
            TargetRoot = targetRoot,
            Scope = scope,
            HomeOld = userHomeOld,
            TargetHome = targetRoot.TrimEnd('\\'),
            PathOld = pathRawValue is null ? null : new EnvVarSnapshot(pathKind, pathRawValue),
            PathNew = new EnvVarSnapshot(pathKind, newRaw),
            RemovedDirs = removed,
            AddedDirs = added,
            HomeChanged = homeChanged,
            PathChanged = pathChanged,
        };
    }
}
