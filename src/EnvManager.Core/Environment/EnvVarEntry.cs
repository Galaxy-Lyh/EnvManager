namespace EnvManager.Core.Environment;

/// <summary>注册表值类型(对应 RegistryValueKind,在 Core 层做映射以保持无 Windows 依赖)。</summary>
public enum EnvVarKind
{
    String,
    ExpandString,
    DWord,
    MultiString,
    Binary,
    Unknown,
}

/// <summary>变量作用域。</summary>
public enum EnvVarScope
{
    User,
    System,
}

/// <summary>
/// 一条环境变量的原始读取结果:RawValue 始终是不展开的注册表原值,
/// 与注册表编辑器中显示的完全一致(如 %JAVA_HOME% 保持字面量)。
/// </summary>
public sealed record EnvVarEntry
{
    public required string Name { get; init; }

    /// <summary>原始值字符串(REG_MULTI_SZ 以换行连接)。</summary>
    public required string RawValue { get; init; }

    public required EnvVarKind Kind { get; init; }

    public required EnvVarScope Scope { get; init; }

    /// <summary>注册表原生类型名,两种语言下均保持一致,便于与注册表编辑器对照。</summary>
    public string KindDisplayName => Kind switch
    {
        EnvVarKind.String => "REG_SZ",
        EnvVarKind.ExpandString => "REG_EXPAND_SZ",
        EnvVarKind.DWord => "REG_DWORD",
        EnvVarKind.MultiString => "REG_MULTI_SZ",
        EnvVarKind.Binary => "REG_BINARY",
        _ => "UNKNOWN",
    };
}
