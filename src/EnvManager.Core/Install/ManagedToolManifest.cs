using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EnvManager.Core.Install;

/// <summary>受管工具清单里的一条安装记录。</summary>
public sealed class ManagedToolEntry
{
    [JsonPropertyName("toolKey")]
    public required string ToolKey { get; set; }

    [JsonPropertyName("version")]
    public required string Version { get; set; }

    [JsonPropertyName("root")]
    public required string Root { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("sha256")]
    public string? Sha256Hex { get; set; }

    [JsonPropertyName("installedAtUtc")]
    public DateTimeOffset InstalledAtUtc { get; set; }
}

/// <summary>%ProgramData%\EnvManager\Tools\manifest.json:记录应用内下载安装的版本。</summary>
public sealed class ManagedToolManifest
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("entries")]
    public List<ManagedToolEntry> Entries { get; set; } = [];

    public static ManagedToolManifest Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var m = JsonSerializer.Deserialize<ManagedToolManifest>(File.ReadAllText(path));
                if (m is not null)
                {
                    return m;
                }
            }
        }
        catch (Exception)
        {
            // 清单损坏按空处理,不阻塞使用
        }

        return new ManagedToolManifest();
    }

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public ManagedToolEntry? Find(string root) => Entries.FirstOrDefault(e =>
        string.Equals(e.Root.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    public void Add(ManagedToolEntry entry)
    {
        Entries.RemoveAll(e => string.Equals(e.Root.TrimEnd('\\'), entry.Root.TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase));
        Entries.Add(entry);
    }

    public bool Remove(string root) => Entries.RemoveAll(e =>
        string.Equals(e.Root.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) > 0;
}
