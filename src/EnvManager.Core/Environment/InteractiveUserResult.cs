namespace EnvManager.Core.Environment;

/// <summary>
/// 交互用户识别结果:即"坐在键盘前"的桌面用户,而不是 UAC 提权所用的管理员账户。
/// 所有用户作用域的注册表读写都必须以该用户的 SID 为根。
/// </summary>
public sealed record InteractiveUserResult
{
    /// <summary>是否成功识别;失败时必须禁止用户作用域写入。</summary>
    public required bool Success { get; init; }

    /// <summary>DOMAIN\User 形式的账户名。</summary>
    public string? Account { get; init; }

    public string? UserName { get; init; }
    public string? Domain { get; init; }

    /// <summary>交互用户的 SID(如 S-1-5-21-...),用于 HKEY_USERS 根。</summary>
    public string? Sid { get; init; }

    /// <summary>Windows 会话 ID。</summary>
    public uint SessionId { get; init; }

    /// <summary>本进程(提权后)运行的账户,用于判断是否跨账户授权。</summary>
    public string? ProcessAccount { get; init; }

    /// <summary>交互用户与提权账户是否同一人。</summary>
    public bool IsSameAsProcessUser { get; init; }

    /// <summary>识别失败时的原因。</summary>
    public string? Error { get; init; }

    /// <summary>用户环境变量注册表根键。</summary>
    public string RegistryRoot => Sid is null ? @"HKEY_USERS\unknown" : $@"HKEY_USERS\{Sid}";

    public static InteractiveUserResult Failed(string error, string? processAccount = null) => new()
    {
        Success = false,
        Error = error,
        ProcessAccount = processAccount,
        IsSameAsProcessUser = false,
    };
}
