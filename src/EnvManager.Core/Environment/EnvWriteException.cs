using System;

namespace EnvManager.Core.Environment;

/// <summary>
/// 写入失败(已完成回滚尝试)。携带错误码与回滚统计,供界面按 13.2 格式展示:
/// 结论 + 是否已回滚 + 错误码 + 技术详情。
/// </summary>
public sealed class EnvWriteException : Exception
{
    public EnvWriteException(string code, string detail, int appliedCount, int rollbackFailures, Exception inner)
        : base(detail, inner)
    {
        Code = code;
        AppliedCount = appliedCount;
        RollbackFailures = rollbackFailures;
    }

    public string Code { get; }

    /// <summary>失败前已成功写入的变量数。</summary>
    public int AppliedCount { get; }

    /// <summary>回滚过程中再次失败的项数(0 = 已完全恢复)。</summary>
    public int RollbackFailures { get; }
}
