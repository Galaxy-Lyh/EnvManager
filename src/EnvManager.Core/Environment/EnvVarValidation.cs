using System.Linq;

namespace EnvManager.Core.Environment;

/// <summary>变量名校验结果(错误码,由界面层翻译为当前语言)。</summary>
public enum NameError
{
    None,
    Empty,
    TooLong,
    InvalidChar,
}

/// <summary>环境变量名/值的基础校验。</summary>
public static class EnvVarValidation
{
    public const int MaxNameLength = 255;

    public static NameError CheckName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return NameError.Empty;
        }

        if (name.Length > MaxNameLength)
        {
            return NameError.TooLong;
        }

        // Windows 环境变量名不允许 '=' 与控制字符(注册表层面也不允许 NUL)
        if (name.Contains('=') || name.Any(char.IsControl))
        {
            return NameError.InvalidChar;
        }

        return NameError.None;
    }

    /// <summary>值中不允许出现 NUL 字符。</summary>
    public static bool IsValueInvalid(string? value) => value is not null && value.Contains('\0');
}
