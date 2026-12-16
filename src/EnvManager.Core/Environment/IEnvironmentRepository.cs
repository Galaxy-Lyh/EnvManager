namespace EnvManager.Core.Environment;

/// <summary>环境变量读取入口(第 5 步只读;第 7 步起扩展写入)。</summary>
public interface IEnvironmentRepository
{
    /// <summary>读取 HKEY_USERS\&lt;sid&gt;\Environment;sid 无效或子键缺失时返回空列表。</summary>
    IReadOnlyList<EnvVarEntry> ReadUserVariables(string? sid);

    /// <summary>读取本机系统环境变量注册表键。</summary>
    IReadOnlyList<EnvVarEntry> ReadSystemVariables();
}
