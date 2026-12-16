using System;
using System.Runtime.InteropServices;
using EnvManager.Core.Environment;
using Microsoft.Win32;

namespace EnvManager.Windows;

/// <summary>
/// 注册表写入器。直接写注册表而不用 setx,长值不会被截断(setx 上限 1024 字符)。
/// </summary>
public sealed class RegistryEnvironmentWriter : IEnvironmentWriter
{
    private const string SystemEnvPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    public void SetValue(EnvVarScope scope, string? sid, string name, EnvVarKind kind, string value)
    {
        if (kind is not (EnvVarKind.String or EnvVarKind.ExpandString))
        {
            throw new ArgumentException("仅支持 REG_SZ / REG_EXPAND_SZ", nameof(kind));
        }

        using var key = OpenEnvKey(scope, sid);
        key.SetValue(name, value, kind == EnvVarKind.ExpandString
            ? RegistryValueKind.ExpandString
            : RegistryValueKind.String);
    }

    public void DeleteValue(EnvVarScope scope, string? sid, string name)
    {
        using var key = OpenEnvKey(scope, sid);
        if (Array.IndexOf(key.GetValueNames(), name) < 0)
        {
            throw new InvalidOperationException($"变量不存在: {name}");
        }

        key.DeleteValue(name, throwOnMissingValue: true);
    }

    public void BroadcastEnvironmentChange()
    {
        // HWND_BROADCAST / WM_SETTINGCHANGE / SMTO_ABORTIFHUNG
        SendMessageTimeout((IntPtr)0xffff, 0x1A, IntPtr.Zero, "Environment", 0x0002, 5000, out _);
    }

    private static RegistryKey OpenEnvKey(EnvVarScope scope, string? sid)
    {
        if (scope == EnvVarScope.System)
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            return hive.OpenSubKey(SystemEnvPath, writable: true)
                ?? throw new InvalidOperationException("系统环境变量注册表键不存在");
        }

        if (string.IsNullOrEmpty(sid))
        {
            throw new InvalidOperationException("交互用户 SID 未知,禁止写入用户环境变量");
        }

        using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        using var sidKey = users.OpenSubKey(sid, writable: true)
            ?? throw new InvalidOperationException($"交互用户注册表配置单元不可写: {sid}");
        // 用户 Environment 子键可能不存在(全新配置文件),需要时创建
        return sidKey.CreateSubKey("Environment", writable: true);
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
