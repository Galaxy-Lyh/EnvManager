using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace EnvManager.Windows;

/// <summary>
/// 8.1-3:从 HKLM 卸载注册表(64 位与 32 位视图 + WOW6432Node)读取 InstallLocation,
/// 发现装在非常见目录的 Java/Maven/Node 安装。只读,不写注册表。
/// </summary>
public static class UninstallRegistryScanner
{
    private static readonly Dictionary<string, string[]> NameHints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["java"] = ["Java", "Temurin", "JDK", "OpenJDK", "Corretto", "Zulu", "Liberica", "Adoptium", "BellSoft"],
        ["maven"] = ["Maven"],
        ["node"] = ["Node.js"],
    };

    private static readonly string[] UninstallPaths =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    public static IReadOnlyList<string> Scan(string toolKey)
    {
        if (!NameHints.TryGetValue(toolKey, out var hints))
        {
            return [];
        }

        var result = new List<string>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                foreach (var path in UninstallPaths)
                {
                    using var root = baseKey.OpenSubKey(path);
                    if (root is null)
                    {
                        continue;
                    }

                    foreach (var sub in root.GetSubKeyNames())
                    {
                        try
                        {
                            using var k = root.OpenSubKey(sub);
                            if (k?.GetValue("DisplayName") is not string display
                                || k?.GetValue("InstallLocation") is not string location)
                            {
                                continue;
                            }

                            if (!hints.Any(h => display.Contains(h, StringComparison.OrdinalIgnoreCase)))
                            {
                                continue;
                            }

                            var dir = location.Trim().Trim('"').TrimEnd('\\');
                            if (dir.Length > 0
                                && !result.Contains(dir, StringComparer.OrdinalIgnoreCase))
                            {
                                result.Add(dir);
                            }
                        }
                        catch (Exception)
                        {
                            // 单个子键无权限/异常,跳过
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 视图不可用(如 32 位系统),忽略
            }
        }

        return result;
    }
}
