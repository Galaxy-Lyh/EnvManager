using System.IO;

namespace EnvManager.App.Services;

/// <summary>受管工具目录:新安装落 %ProgramFiles%\EnvManager\Tools(应用以管理员运行);
/// 旧版 %ProgramData%\EnvManager\Tools 仍作为扫描根兼容已装工具。</summary>
public static class ManagedPaths
{
    public static string ToolsRoot { get; } = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles),
        "EnvManager", "Tools");

    public static string LegacyToolsRoot { get; } = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
        "EnvManager", "Tools");
}
