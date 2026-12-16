using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.RuntimeStacks;
using Microsoft.Win32;

namespace EnvManager.Windows;

/// <summary>
/// 24.3:扫描 HKLM 卸载注册表(64 位与 32 位视图)中的 "Visual C++" 条目,
/// 架构按注册表视图判定(x64 结果不能代表 x86)。只读,不写注册表。
/// </summary>
public static class VCppUninstallScanner
{
    private const string UninstallPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static IReadOnlyList<VCppUninstallEntry> Scan()
    {
        var result = new List<VCppUninstallEntry>();
        foreach (var (view, arch) in new[]
                 {
                     (RegistryView.Registry64, RuntimeArch.X64),
                     (RegistryView.Registry32, RuntimeArch.X86),
                 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var root = baseKey.OpenSubKey(UninstallPath);
                if (root is null)
                {
                    continue;
                }

                foreach (var sub in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(sub);
                        if (k?.GetValue("DisplayName") is not string display)
                        {
                            continue;
                        }

                        if (!display.Contains("Visual C++", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var version = k.GetValue("DisplayVersion") as string;
                        var productCode = k.GetValue("ProductCode") as string;
                        var entry = new VCppUninstallEntry(display, version, arch, productCode);
                        if (!result.Any(r =>
                                r.DisplayName.Equals(entry.DisplayName, StringComparison.OrdinalIgnoreCase)
                                && r.DisplayVersion == entry.DisplayVersion
                                && r.Arch == entry.Arch))
                        {
                            result.Add(entry);
                        }
                    }
                    catch (Exception)
                    {
                        // 单个子键无权限/异常,跳过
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
