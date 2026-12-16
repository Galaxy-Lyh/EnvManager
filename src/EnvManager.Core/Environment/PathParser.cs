using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace EnvManager.Core.Environment;

/// <summary>一次 %VAR% 展开的结果。</summary>
public sealed record PathExpansion(
    string Value,
    bool FullyExpanded,
    bool HasCycle,
    IReadOnlyList<string> Unresolved);

/// <summary>
/// PATH 拆分/合并/展开。原则:Split→Join 必须无损,原始条目内容不被“顺手修复”。
/// </summary>
public static class PathParser
{
    private static readonly Regex Token = new(@"%([^%]+)%", RegexOptions.Compiled);
    private const int MaxDepth = 16;

    public static List<string> Split(string? raw) =>
        string.IsNullOrEmpty(raw) ? [] : raw!.Split(';').ToList();

    /// <summary>用分号原样连接;与 Split 互为逆操作。</summary>
    public static string Join(IEnumerable<string> entries) => string.Join(";", entries);

    /// <summary>空条目(纯空白)单独成态,供体检标记。</summary>
    public static bool IsBlank(string entry) => string.IsNullOrWhiteSpace(entry);

    /// <summary>
    /// 展开 %VAR% 引用。lookup 返回 null 表示变量不存在(保留字面量并记入 Unresolved);
    /// 递归展开上限 16 层,检测到环时 HasCycle=true 并停止。
    /// </summary>
    public static PathExpansion Expand(string entry, Func<string, string?> lookup)
    {
        var unresolved = new List<string>();
        var cycle = false;
        var current = entry;

        for (var depth = 0; depth < MaxDepth; depth++)
        {
            var tokens = Token.Matches(current);
            if (tokens.Count == 0)
            {
                return new PathExpansion(current, unresolved.Count == 0 && !cycle, cycle, unresolved);
            }
            var anyExpanded = false;
            current = Token.Replace(current, m =>
            {
                var name = m.Groups[1].Value;
                var value = lookup(name);
                if (value is null)
                {
                    if (!unresolved.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        unresolved.Add(name);
                    }

                    return m.Value; // 保留 %NAME% 字面量
                }

                // 自引用:值里再次出现同名 token 视为环
                if (Token.IsMatch(value) && value.Contains("%" + name + "%", StringComparison.OrdinalIgnoreCase))
                {
                    cycle = true;
                    return m.Value;
                }

                anyExpanded = true;
                return value;
            });

            if (!anyExpanded)
            {
                // 剩余 token 都解析不了(或成环被保留字面量),不再迭代
                return new PathExpansion(current, false, cycle, unresolved);
            }
        }

        // 达到深度上限仍在展开 → 视为环
        return new PathExpansion(current, false, true, unresolved);
    }

    /// <summary>比较用规范化:去首尾空白、去末尾反斜杠、忽略大小写。</summary>
    public static string NormalizeForCompare(string entry)
    {
        var s = entry.Trim().Trim('"');
        s = s.TrimEnd('\\');
        return s.ToUpperInvariant();
    }

    /// <summary>是否为绝对路径(展开后判断)。</summary>
    public static bool IsAbsolute(string expanded)
    {
        var s = expanded.Trim().Trim('"');
        if (s.Length < 3)
        {
            return false;
        }

        // 盘符:\ 或 UNC \\
        return (char.IsLetter(s[0]) && s[1] == ':' && (s[2] == '\\' || s[2] == '/'))
            || (s[0] == '\\' && s[1] == '\\');
    }
}
