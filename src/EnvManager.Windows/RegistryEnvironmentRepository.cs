using System;
using System.Collections.Generic;
using EnvManager.Core.Environment;
using Microsoft.Win32;

namespace EnvManager.Windows;

/// <summary>
/// 从注册表读取环境变量原始值。
/// 关键点:GetValue 使用 DoNotExpandEnvironmentNames,REG_EXPAND_SZ 中的
/// %JAVA_HOME% 等引用不会被展开,与注册表编辑器显示一致。
/// </summary>
public sealed class RegistryEnvironmentRepository : IEnvironmentRepository
{
    private const string SystemEnvPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string UserEnvSubKey = "Environment";

    public IReadOnlyList<EnvVarEntry> ReadUserVariables(string? sid)
    {
        if (string.IsNullOrEmpty(sid))
        {
            return [];
        }

        using var hive = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        using var sidKey = hive.OpenSubKey(sid, writable: false);
        using var envKey = sidKey?.OpenSubKey(UserEnvSubKey, writable: false);
        return envKey is null ? [] : ReadValues(envKey, EnvVarScope.User);
    }

    public IReadOnlyList<EnvVarEntry> ReadSystemVariables()
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var envKey = hive.OpenSubKey(SystemEnvPath, writable: false);
        return envKey is null ? [] : ReadValues(envKey, EnvVarScope.System);
    }

    private static IReadOnlyList<EnvVarEntry> ReadValues(RegistryKey key, EnvVarScope scope)
    {
        var list = new List<EnvVarEntry>();
        foreach (var name in key.GetValueNames())
        {
            // 跳过(默认)值
            if (name.Length == 0)
            {
                continue;
            }

            EnvVarKind kind;
            try
            {
                kind = MapKind(key.GetValueKind(name));
            }
            catch (Exception)
            {
                kind = EnvVarKind.Unknown;
            }

            object? raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            list.Add(new EnvVarEntry
            {
                Name = name,
                RawValue = ToDisplayString(raw),
                Kind = kind,
                Scope = scope,
            });
        }

        list.Sort(static (a, b) => string.CompareOrdinal(a.Name.ToUpperInvariant(), b.Name.ToUpperInvariant()));
        return list;
    }

    private static EnvVarKind MapKind(RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.String => EnvVarKind.String,
        RegistryValueKind.ExpandString => EnvVarKind.ExpandString,
        RegistryValueKind.DWord => EnvVarKind.DWord,
        RegistryValueKind.MultiString => EnvVarKind.MultiString,
        RegistryValueKind.Binary => EnvVarKind.Binary,
        _ => EnvVarKind.Unknown,
    };

    private static string ToDisplayString(object? raw) => raw switch
    {
        null => "",
        string s => s,
        string[] parts => string.Join(System.Environment.NewLine, parts),
        int dword => dword.ToString(),
        byte[] bytes => BitConverter.ToString(bytes).Replace("-", ""),
        _ => raw.ToString() ?? "",
    };
}
