using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace EnvManager.Core.Tools;

public interface IToolDetector
{
    string Key { get; }
    ToolInfo Detect(ToolDetectionContext ctx);
}

/// <summary>检测器公共工具:PATH 查找、HOME 解析、常见目录扫描、版本解析。</summary>
internal static class ToolProbe
{
    /// <summary>按生效顺序找第一个存在 &lt;dir&gt;\&lt;exe&gt; 的路径。</summary>
    public static string? FindOnPath(string exe, ToolDetectionContext ctx)
    {
        foreach (var dir in ctx.PathDirs)
        {
            var file = dir + "\\" + exe;
            if (ctx.Fs.FileExists(file))
            {
                return file;
            }
        }

        return null;
    }

    /// <summary>HOME 变量已设置且 bin 子目录下可执行文件存在时,返回 HOME 值。</summary>
    public static string? ResolveHome(string[] varNames, string exeRelPath, ToolDetectionContext ctx)
    {
        foreach (var name in varNames)
        {
            var value = ctx.LookupVar(name);
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var home = value.Trim().Trim('"').TrimEnd('\\');
            if (home.Length > 0 && ctx.Fs.FileExists(home + "\\" + exeRelPath))
            {
                return home;
            }
        }

        return null;
    }

    /// <summary>
    /// 在常见根目录下按模式扫描安装目录(如 Program Files\Java\*\bin\java.exe)。
    /// pattern 形如 @"Java\jdk*" 或 @"nodejs\node.exe"(相对根目录);取修改时间最新的一个。
    /// </summary>
    public static string? FindInCommonRoots(string pattern, ToolDetectionContext ctx)
    {
        string? best = null;
        DateTime bestTime = DateTime.MinValue;
        foreach (var hit in MatchAll(pattern, ctx))
        {
            var t = ctx.Fs.LastWriteTime(hit);
            if (best is null || t > bestTime)
            {
                best = hit;
                bestTime = t;
            }
        }

        return best;
    }

    /// <summary>所有常见根目录下的模式命中(目录或文件)。</summary>
    public static List<string> MatchAll(string pattern, ToolDetectionContext ctx)
    {
        var result = new List<string>();
        foreach (var root in ctx.CommonRoots)
        {
            result.AddRange(MatchUnder(root, pattern, ctx.Fs));
        }

        return result;
    }

    private static IEnumerable<string> MatchUnder(string root, string pattern, IFileSystemProbe fs)
    {
        var parts = pattern.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var current = new List<string> { root.TrimEnd('\\') };
        foreach (var part in parts)
        {
            var next = new List<string>();
            foreach (var dir in current)
            {
                if (!part.Contains('*'))
                {
                    var direct = dir + "\\" + part;
                    // 中间段是目录,最后一段可能是文件:FileExists/DirectoryExists 都算候选继续
                    if (fs.DirectoryExists(direct))
                    {
                        next.Add(direct);
                    }
                    else if (fs.FileExists(direct))
                    {
                        next.Add(direct);
                    }

                    continue;
                }

                var prefix = part[..part.IndexOf('*')];
                foreach (var sub in fs.ListDirectories(dir))
                {
                    var name = System.IO.Path.GetFileName(sub);
                    if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        next.Add(sub);
                    }
                }
            }

            current = next;
            if (current.Count == 0)
            {
                break;
            }
        }

        return current.Where(p => fs.FileExists(p) || fs.DirectoryExists(p));
    }

    /// <summary>运行版本命令;返回 (结果, 解析出的版本或 null)。TimedOut/失败时版本为 null。</summary>
    public static (ProcessResult? Result, string? Version) TryVersion(
        string? commandPath,
        IReadOnlyList<string> args,
        Regex versionRegex,
        ToolDetectionContext ctx)
    {
        if (commandPath is null)
        {
            return (null, null);
        }

        var res = ctx.Runner.Run(commandPath, args, ToolDetectionContext.VersionTimeoutMs, ctx.ChildEnv);
        if (res.TimedOut)
        {
            return (res, null);
        }

        var m = versionRegex.Match(res.Combined);
        return (res, m.Success ? m.Groups[1].Value : null);
    }

    public static string Snippet(string? s, int max = 160)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return "";
        }

        s = s.Trim().ReplaceLineEndings(" | ");
        return s.Length <= max ? s : s[..max] + "…";
    }
}
