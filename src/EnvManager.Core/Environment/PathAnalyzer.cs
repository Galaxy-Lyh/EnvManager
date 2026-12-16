using System;
using System.Collections.Generic;
using System.Linq;

namespace EnvManager.Core.Environment;

public enum PathIssue
{
    Ok,
    Blank,
    Unresolved,
    Cycle,
    Relative,
    Missing,
    Duplicate,
    /// <summary>条目被引号包裹(如 "C:\tools"),多数场景仍可命中但属于异常写法。</summary>
    Quoted,
    /// <summary>无法验证(网络目录超时、权限不足等),不得误报为垃圾路径。</summary>
    Uncertain,
}

/// <summary>一个 PATH 条目的体检结果。</summary>
public sealed record PathDiagnosis
{
    public required EnvVarScope Scope { get; init; }
    public required int Index { get; init; }
    public required string Raw { get; init; }
    public required string Expanded { get; init; }
    /// <summary>主要问题(按优先级取第一个)。</summary>
    public required PathIssue Issue { get; init; }
    public IReadOnlyList<string> UnresolvedVariables { get; init; } = [];
}

/// <summary>
/// PATH 体检:按“系统 → 用户”的诊断顺序共享重复集合(用户条目与系统条目重复也会被标出)。
/// exists 返回 null 表示无法确定(网络/权限),对应 Uncertain,不误报 Missing。
/// </summary>
public static class PathAnalyzer
{
    public static List<PathDiagnosis> Analyze(
        IReadOnlyList<string> systemEntries,
        IReadOnlyList<string> userEntries,
        Func<string, string?> lookup,
        Func<string, bool?>? exists = null)
    {
        var result = new List<PathDiagnosis>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Pass(EnvVarScope scope, IReadOnlyList<string> entries)
        {
            for (var i = 0; i < entries.Count; i++)
            {
                var raw = entries[i];
                var diag = new PathDiagnosis { Scope = scope, Index = i, Raw = raw, Expanded = raw, Issue = PathIssue.Ok };

                if (PathParser.IsBlank(raw))
                {
                    result.Add(diag with { Issue = PathIssue.Blank });
                    continue;
                }

                // 引号包裹:去掉引号后继续正常体检,若无其它问题则报 Quoted
                var quoted = raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"';
                var exp = PathParser.Expand(quoted ? raw[1..^1] : raw, lookup);
                diag = diag with { Expanded = exp.Value };

                if (exp.HasCycle)
                {
                    result.Add(diag with { Issue = PathIssue.Cycle, UnresolvedVariables = exp.Unresolved });
                    continue;
                }

                if (exp.Unresolved.Count > 0)
                {
                    result.Add(diag with { Issue = PathIssue.Unresolved, UnresolvedVariables = exp.Unresolved });
                    continue;
                }

                if (!PathParser.IsAbsolute(exp.Value))
                {
                    result.Add(diag with { Issue = PathIssue.Relative });
                    continue;
                }

                var norm = PathParser.NormalizeForCompare(exp.Value);
                if (!seen.Add(norm))
                {
                    result.Add(diag with { Issue = PathIssue.Duplicate });
                    continue;
                }

                var issue = exists is null
                    ? PathIssue.Ok
                    : exists(exp.Value) switch
                    {
                        null => PathIssue.Uncertain,
                        true => PathIssue.Ok,
                        false => PathIssue.Missing,
                    };
                if (issue == PathIssue.Ok && quoted)
                {
                    issue = PathIssue.Quoted;
                }

                result.Add(diag with { Issue = issue });
            }
        }

        Pass(EnvVarScope.System, systemEntries);
        Pass(EnvVarScope.User, userEntries);
        return result;
    }

    /// <summary>Windows 系统 PATH 应有的标准目录(注册表原始写法,可直接写回)。</summary>
    public static readonly string[] SystemPathStandardDirs =
    [
        @"%SystemRoot%\system32",
        @"%SystemRoot%",
        @"%SystemRoot%\System32\Wbem",
        @"%SystemRoot%\System32\WindowsPowerShell\v1.0\",
        @"%SystemRoot%\System32\OpenSSH\",
    ];

    /// <summary>
    /// 检测系统 PATH 中缺失且磁盘上真实存在的标准目录,返回模板原文列表(保持标准顺序)。
    /// 磁盘上不存在(如未装 OpenSSH)则不报,避免建议加无效路径。
    /// </summary>
    public static List<string> MissingSystemStandardDirs(
        IReadOnlyList<string> systemEntries,
        Func<string, string?> lookup,
        Func<string, bool> exists)
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in systemEntries)
        {
            if (PathParser.IsBlank(e))
            {
                continue;
            }

            var quoted = e.Length >= 2 && e[0] == '"' && e[^1] == '"';
            var exp = PathParser.Expand(quoted ? e[1..^1] : e, lookup).Value;
            present.Add(PathParser.NormalizeForCompare(exp));
        }

        var missing = new List<string>();
        foreach (var tpl in SystemPathStandardDirs)
        {
            var exp = PathParser.Expand(tpl, lookup).Value;
            if (!present.Contains(PathParser.NormalizeForCompare(exp)) && exists(exp))
            {
                missing.Add(tpl);
            }
        }

        return missing;
    }
}
