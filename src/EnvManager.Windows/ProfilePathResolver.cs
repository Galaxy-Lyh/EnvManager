using Microsoft.Win32;

namespace EnvManager.Windows;

/// <summary>从 ProfileList 解析 SID 对应的用户配置文件目录。</summary>
public static class ProfilePathResolver
{
    public static string? Resolve(string? sid)
    {
        if (string.IsNullOrEmpty(sid))
        {
            return null;
        }

        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
            return key?.GetValue("ProfileImagePath") as string;
        }
        catch
        {
            return null;
        }
    }
}
