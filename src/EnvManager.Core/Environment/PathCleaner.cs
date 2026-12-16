using System;
using System.Collections.Generic;

namespace EnvManager.Core.Environment;

public enum CleanKind
{
    Duplicate,
    Blank,
    Missing,
}

/// <summary>一条智能清理建议(对应删除一个 PATH 条目)。</summary>
public sealed record PathCleanSuggestion
{
    public required EnvVarScope Scope { get; init; }
    public required int Index { get; init; }
    public required string Raw { get; init; }
    public required CleanKind Kind { get; init; }
    /// <summary>是否默认勾选(网络路径/程序安装目录默认不勾选)。</summary>
    public required bool DefaultSelected { get; init; }
}

/// <summary>
/// 基于体检结果生成清理建议:重复(体检已保留第一条)、空条目、目录不存在。
/// 未解析/循环/相对/无法验证的条目一律不建议,避免误删。
/// </summary>
public static class PathCleaner
{
    public static List<PathCleanSuggestion> Suggest(IReadOnlyList<PathDiagnosis> diagnostics)
    {
        var list = new List<PathCleanSuggestion>();
        foreach (var d in diagnostics)
        {
            CleanKind? kind = d.Issue switch
            {
                PathIssue.Blank => CleanKind.Blank,
                PathIssue.Duplicate => CleanKind.Duplicate,
                PathIssue.Missing => CleanKind.Missing,
                _ => null,
            };
            if (kind is null)
            {
                continue;
            }

            list.Add(new PathCleanSuggestion
            {
                Scope = d.Scope,
                Index = d.Index,
                Raw = d.Raw,
                Kind = kind.Value,
                DefaultSelected = kind.Value != CleanKind.Missing || !IsRiskyMissing(d.Expanded),
            });
        }

        return list;
    }

    /// <summary>需要人工确认的失效目录:网络路径(UNC)或程序安装目录,不默认清理。</summary>
    public static bool IsRiskyMissing(string expanded)
    {
        var s = expanded.Trim().Trim('"');
        if (s.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var seg in new[] { @"program files", @"program files (x86)", @"programdata", @"windowsapps" })
        {
            if (s.Contains(@"\" + seg, StringComparison.OrdinalIgnoreCase)
                || s.StartsWith(seg, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
