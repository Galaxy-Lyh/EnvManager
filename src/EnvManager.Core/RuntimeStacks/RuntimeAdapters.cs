using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EnvManager.Core.RuntimeStacks;

/// <summary>
/// 方式 B(24.3):用户/企业自定义安装适配器——登记某 exe 的静默参数与成功退出码,
/// 由 RuntimeInstallService 统一执行。
/// </summary>
public sealed record RuntimeAdapterConfig
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }

    /// <summary>安装程序完整路径。</summary>
    public required string ExecutablePath { get; init; }

    /// <summary>登记时记录的 SHA256(十六进制);null=未记录,需人工确认。</summary>
    public string? Sha256 { get; init; }

    /// <summary>静默参数;支持 {log} 占位符。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>视为成功的退出码。</summary>
    public int[] SuccessExitCodes { get; init; } = [0, 3010];

    /// <summary>视为"成功但需重启"的退出码。</summary>
    public int[] RequiresRebootExitCodes { get; init; } = [3010];

    /// <summary>登记来源/确认人(审计用)。</summary>
    public string? VerifiedBy { get; init; }
}

/// <summary>适配器清单读写:损坏/缺失一律返回空表,不抛;写入用临时文件+Move 原子替换。</summary>
public static class RuntimeAdapters
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static List<RuntimeAdapterConfig> Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            var list = JsonSerializer.Deserialize<List<RuntimeAdapterConfig>>(
                File.ReadAllText(path), JsonOptions);
            return list ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    public static void Save(string path, List<RuntimeAdapterConfig> items)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(items, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>比对当前文件哈希与登记哈希;无登记哈希或无哈希函数→ false(需人工确认)。</summary>
    public static bool HashMatches(RuntimeAdapterConfig cfg, Func<string, string?>? computeSha256)
    {
        if (string.IsNullOrWhiteSpace(cfg.Sha256) || computeSha256 is null)
        {
            return false;
        }

        var actual = computeSha256(cfg.ExecutablePath);
        return actual is not null
               && string.Equals(actual.Trim(), cfg.Sha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
