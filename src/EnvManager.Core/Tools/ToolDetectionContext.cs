using System;
using System.Collections.Generic;
using EnvManager.Core.Environment;

namespace EnvManager.Core.Tools;

public sealed record ProcessResult(bool TimedOut, int? ExitCode, string StdOut, string StdErr)
{
    public bool Success => ExitCode == 0 && !TimedOut;
    public string Combined => StdOut + "\n" + StdErr;
}

/// <summary>进程执行抽象(Windows 层实现;单测用假实现)。</summary>
public interface IProcessRunner
{
    ProcessResult Run(string fileName, IReadOnlyList<string> args, int timeoutMs);
}

/// <summary>文件系统探测抽象。</summary>
public interface IFileSystemProbe
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    DateTime LastWriteTime(string path);
    /// <summary>目录不存在/无权限时返回空序列。</summary>
    IReadOnlyList<string> ListDirectories(string path);
}

/// <summary>检测器可用的环境快照。</summary>
public sealed class ToolDetectionContext
{
    /// <summary>读取环境变量合并值(系统+用户);不存在返回 null。</summary>
    public required Func<string, string?> LookupVar { get; init; }

    /// <summary>展开后的 PATH 目录,按生效顺序(系统 → 用户)。</summary>
    public required IReadOnlyList<string> PathDirs { get; init; }

    public required IFileSystemProbe Fs { get; init; }
    public required IProcessRunner Runner { get; init; }

    /// <summary>常见安装根目录(如 Program Files、Program Files (x86))。</summary>
    public IReadOnlyList<string> CommonRoots { get; init; } = [];

    /// <summary>8.1-3:从注册表卸载信息枚举候选安装目录(Windows 层实现;未设置时跳过该来源)。</summary>
    public Func<string, IReadOnlyList<string>>? UninstallProbe { get; init; }

    public const int VersionTimeoutMs = 8000;

    /// <summary>把系统/用户 PATH 条目展开为去重后的生效目录列表。</summary>
    public static List<string> BuildPathDirs(
        IReadOnlyList<string> systemEntries,
        IReadOnlyList<string> userEntries,
        Func<string, string?> lookup)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scopeEntries in new[] { systemEntries, userEntries })
        {
            foreach (var raw in scopeEntries)
            {
                if (PathParser.IsBlank(raw))
                {
                    continue;
                }

                var exp = PathParser.Expand(raw, lookup);
                if (!exp.FullyExpanded)
                {
                    continue;
                }

                var dir = exp.Value.Trim().Trim('"').TrimEnd('\\');
                if (dir.Length > 0 && seen.Add(PathParser.NormalizeForCompare(dir)))
                {
                    result.Add(dir);
                }
            }
        }

        return result;
    }
}
