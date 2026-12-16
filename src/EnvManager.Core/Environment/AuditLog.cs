using System;
using System.Collections.Generic;
using System.IO;

namespace EnvManager.Core.Environment;

/// <summary>
/// 写入审计日志(14.1-2):每次事务一行,记录时间、事务 ID、作用域、动作、变量名、结果与耗时。
/// 只记录变量名,不记录任何值(敏感值不落盘)。按天一个文件,目录由宿主应用配置。
/// </summary>
public static class AuditLog
{
    private static readonly object Gate = new();
    private static string? _directory;

    public static void Configure(string directory) => _directory = directory;

    public static void Write(
        string transactionId,
        string scope,
        string action,
        string result,
        long durationMs,
        IReadOnlyList<string> variableNames)
    {
        var dir = _directory;
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(dir);
                var line = string.Join('\t',
                    DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                    transactionId, scope, action, string.Join(",", variableNames), result, durationMs + "ms");
                File.AppendAllText(
                    Path.Combine(dir, $"audit-{DateTime.Now:yyyyMMdd}.log"),
                    line + System.Environment.NewLine);
            }
        }
        catch (Exception)
        {
            // 审计失败不影响主流程
        }
    }
}
