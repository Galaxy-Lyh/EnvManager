using System;
using Microsoft.Win32;

namespace EnvManager.Windows;

/// <summary>
/// .NET Framework 4.x 检测:读 HKLM NDP\v4\Full 的 Release 值映射版本
/// (微软官方判定表)。只读,不写注册表;读取失败按未安装处理。
/// </summary>
public static class NetFrameworkProbe
{
    private const string NdpPath = @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full";

    /// <summary>返回 (是否含 4.8+,版本显示文本);探测失败为 (false, null)。</summary>
    public static (bool Has48OrNewer, string? Version) Detect()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(NdpPath);
            if (key?.GetValue("Release") is not int release)
            {
                return (false, null);
            }

            return (release >= 528040, Map(release));
        }
        catch (Exception)
        {
            return (false, null);
        }
    }

    /// <summary>Release → 版本显示文本(取不低于该 Release 的最高已知档)。</summary>
    internal static string? Map(int release) => release switch
    {
        >= 533320 => "4.8.1",
        >= 528040 => "4.8",
        >= 461808 => "4.7.2",
        >= 461308 => "4.7.1",
        >= 460798 => "4.7",
        >= 394802 => "4.6.2",
        >= 394294 => "4.6.1",
        >= 393295 => "4.6",
        >= 379893 => "4.5.2",
        >= 378675 => "4.5.1",
        >= 378389 => "4.5",
        _ => null,
    };
}
