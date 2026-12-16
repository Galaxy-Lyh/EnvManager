using System;
using System.IO;

namespace EnvManager.Core.Install;

/// <summary>ZIP 条目名安全检查(ZIP Slip / 绝对路径 / 盘符 / 穿越)。</summary>
public static class ZipSafety
{
    /// <summary>条目名是否不安全:空名、绝对路径、含盘符、任一目录段为 ".."。</summary>
    public static bool IsUnsafeEntryName(string entryName)
    {
        if (string.IsNullOrEmpty(entryName))
        {
            return true;
        }

        if (entryName.Contains(':') || Path.IsPathRooted(entryName))
        {
            return true;
        }

        foreach (var seg in entryName.Split('/', '\\'))
        {
            if (seg == "..")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>解析后的完整路径必须仍位于目标根目录之内(双保险)。</summary>
    public static bool IsWithin(string rootFull, string targetFull)
    {
        var root = rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return targetFull.Length > root.Length
               && targetFull.StartsWith(root, StringComparison.OrdinalIgnoreCase)
               && (targetFull[root.Length] == Path.DirectorySeparatorChar
                   || targetFull[root.Length] == Path.AltDirectorySeparatorChar);
    }
}
