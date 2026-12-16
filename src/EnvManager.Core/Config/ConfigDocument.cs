using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using EnvManager.Core.Environment;

namespace EnvManager.Core.Config;

/// <summary>配置文档校验错误码(由界面层翻译为当前语言)。</summary>
public enum ConfigErrorKind
{
    TooLarge,
    InvalidJson,
    UnsupportedSchema,
    InvalidName,
    InvalidValue,
    InvalidKind,
    InvalidScope,
    Duplicate,
}

/// <summary>解析/校验配置文档失败。</summary>
public sealed class ConfigException : Exception
{
    public ConfigErrorKind Kind { get; }

    /// <summary>相关变量名或附加信息(用于错误提示)。</summary>
    public string? Detail { get; }

    public ConfigException(ConfigErrorKind kind, string? detail = null)
        : base($"{kind}: {detail}")
    {
        Kind = kind;
        Detail = detail;
    }
}

/// <summary>
/// 环境变量配置交换文档(schemaVersion=1)。
/// 仅收录 REG_SZ / REG_EXPAND_SZ 两种可安全往返的类型;敏感命名变量默认排除。
/// </summary>
public sealed class ConfigDocument
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>文档大小上限(5 MB),防止恶意/误操作超大文件拖垮解析。</summary>
    public const int MaxDocumentBytes = 5 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string? ExportedAt { get; set; }

    public List<ConfigVar> Variables { get; set; } = [];

    /// <summary>文档中的一条变量。</summary>
    public sealed class ConfigVar
    {
        /// <summary>"user" 或 "system"。</summary>
        public string Scope { get; set; } = "user";
        public string Name { get; set; } = "";
        /// <summary>"REG_SZ" 或 "REG_EXPAND_SZ"。</summary>
        public string Kind { get; set; } = "REG_SZ";
        public string Value { get; set; } = "";
    }

    public static string KindName(EnvVarKind kind) =>
        kind == EnvVarKind.ExpandString ? "REG_EXPAND_SZ" : "REG_SZ";

    /// <summary>从选中的变量构建导出文档(跳过不支持的类型;includeSensitive=false 时跳过敏感名)。</summary>
    public static ConfigDocument Build(IEnumerable<EnvVarEntry> entries, bool includeSensitive)
    {
        var doc = new ConfigDocument
        {
            ExportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        };
        foreach (var e in entries)
        {
            if (e.Kind is not (EnvVarKind.String or EnvVarKind.ExpandString))
            {
                continue;
            }

            if (!includeSensitive && EnvVarSecurity.IsSensitiveName(e.Name))
            {
                continue;
            }

            doc.Variables.Add(new ConfigVar
            {
                Scope = e.Scope == EnvVarScope.User ? "user" : "system",
                Name = e.Name,
                Kind = KindName(e.Kind),
                Value = e.RawValue,
            });
        }

        return doc;
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>解析并校验文档,返回可导入的变量列表;任何不合法项直接抛 ConfigException。</summary>
    public static List<EnvVarEntry> Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxDocumentBytes)
        {
            throw new ConfigException(ConfigErrorKind.TooLarge);
        }

        ConfigDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<ConfigDocument>(json, ReadOptions);
        }
        catch (JsonException)
        {
            throw new ConfigException(ConfigErrorKind.InvalidJson);
        }

        if (doc is null)
        {
            throw new ConfigException(ConfigErrorKind.InvalidJson);
        }

        if (doc.SchemaVersion != CurrentSchemaVersion)
        {
            throw new ConfigException(ConfigErrorKind.UnsupportedSchema,
                doc.SchemaVersion.ToString());
        }

        var seen = new HashSet<(EnvVarScope Scope, string NameUpper)>(
            new ValueTupleComparer());
        var result = new List<EnvVarEntry>();
        foreach (var v in doc.Variables)
        {
            if (EnvVarValidation.CheckName(v.Name) != NameError.None)
            {
                throw new ConfigException(ConfigErrorKind.InvalidName, v.Name);
            }

            if (EnvVarValidation.IsValueInvalid(v.Value))
            {
                throw new ConfigException(ConfigErrorKind.InvalidValue, v.Name);
            }

            var scope = v.Scope switch
            {
                "user" => EnvVarScope.User,
                "system" => EnvVarScope.System,
                _ => throw new ConfigException(ConfigErrorKind.InvalidScope, v.Name),
            };

            var kind = v.Kind switch
            {
                "REG_SZ" => EnvVarKind.String,
                "REG_EXPAND_SZ" => EnvVarKind.ExpandString,
                _ => throw new ConfigException(ConfigErrorKind.InvalidKind, v.Name),
            };

            if (!seen.Add((scope, v.Name.ToUpperInvariant())))
            {
                throw new ConfigException(ConfigErrorKind.Duplicate, v.Name);
            }

            result.Add(new EnvVarEntry
            {
                Name = v.Name,
                RawValue = v.Value,
                Kind = kind,
                Scope = scope,
            });
        }

        return result;
    }

    /// <summary>
    /// Path 合并:保留现有条目及顺序,把文档中存在而现有缺失的条目追加到末尾
    /// (按 NormalizeForCompare 归一化后忽略大小写比较)。
    /// </summary>
    public static string MergePathEntries(string? existingRaw, string incomingRaw)
    {
        var existing = PathParser.Split(existingRaw);
        var known = existing.Select(PathParser.NormalizeForCompare)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<string>();
        foreach (var entry in PathParser.Split(incomingRaw))
        {
            if (known.Add(PathParser.NormalizeForCompare(entry)))
            {
                added.Add(entry);
            }
        }

        return PathParser.Join(existing.Concat(added));
    }

    private sealed class ValueTupleComparer : IEqualityComparer<(EnvVarScope, string)>
    {
        public bool Equals((EnvVarScope, string) a, (EnvVarScope, string) b) =>
            a.Item1 == b.Item1 && string.Equals(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((EnvVarScope, string) v) =>
            HashCode.Combine(v.Item1, v.Item2.ToUpperInvariant());
    }
}
