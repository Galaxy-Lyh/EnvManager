using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace EnvManager.Windows;

/// <summary>
/// 按安装目录反查注册表卸载信息中的静默卸载命令(QuietUninstallString 优先,其次 UninstallString),
/// 供官方安装器装的版本(Git/Python 等)卸载时调用;只读注册表,不写。
/// </summary>
public static class UninstallCommandLookup
{
    private static readonly (RegistryHive Hive, string Path)[] Sources =
    [
        (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
    ];

    /// <summary>找 InstallLocation 与目录匹配(或为目录前缀)的卸载命令;找不到返回 null。</summary>
    public static string? Find(string root)
    {
        var target = Normalize(root);
        if (target.Length == 0)
        {
            return null;
        }

        string? fallback = null;
        foreach (var (hive, path) in Sources)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var rootKey = baseKey.OpenSubKey(path);
                    if (rootKey is null)
                    {
                        continue;
                    }

                    foreach (var sub in rootKey.GetSubKeyNames())
                    {
                        try
                        {
                            using var k = rootKey.OpenSubKey(sub);
                            if (k?.GetValue("InstallLocation") is not string location)
                            {
                                continue;
                            }

                            var dir = Normalize(location);
                            if (dir.Length == 0
                                || !string.Equals(dir, target, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            var quiet = k.GetValue("QuietUninstallString") as string;
                            if (!string.IsNullOrWhiteSpace(quiet))
                            {
                                return quiet;
                            }

                            fallback ??= k.GetValue("UninstallString") as string;
                        }
                        catch (Exception)
                        {
                            // 单个子键无权限/异常,跳过
                        }
                    }
                }
                catch (Exception)
                {
                    // 视图不可用,忽略
                }
            }
        }

        return fallback;
    }

    private static string Normalize(string value) =>
        value.Trim().Trim('"').TrimEnd('\\');
}
