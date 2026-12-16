using System.Text.RegularExpressions;

namespace EnvManager.Core.Environment;

/// <summary>敏感变量判定:命中即界面默认掩码、快照中值受 DPAPI 保护。</summary>
public static class EnvVarSecurity
{
    private static readonly Regex SensitiveName = new(
        @"(PASS|PWD|TOKEN|SECRET|KEY|CRED|AUTH|PRIVATE|CERT|CONNECTION_STRING|COOKIE)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsSensitiveName(string name) => SensitiveName.IsMatch(name);
}
