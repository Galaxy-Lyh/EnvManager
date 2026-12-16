using System;
using System.IO;
using System.Text.Json;

namespace EnvManager.Core.Settings;

/// <summary>
/// 应用设置持久化。默认目录为交互用户的 %LocalAppData%\EnvManager(由 App 启动时 Configure);
/// 未配置时回退进程账户 %APPDATA%\EnvManager。保存采用临时文件 + 原子替换,避免崩溃损坏 JSON。
/// </summary>
public static class SettingsStore
{
    private static string? _directory;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>旧版(进程账户 Roaming)路径,仅用于一次性迁移读取。</summary>
    private static string LegacyFilePath => Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
        "EnvManager", "settings.json");

    private static string Dir => _directory ?? Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
        "EnvManager");

    private static string FilePath => Path.Combine(Dir, "settings.json");

    /// <summary>App 启动识别出交互用户后调用,把设置锚定到该用户的 LocalAppData。</summary>
    public static void Configure(string directory)
    {
        _directory = directory;
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                if (loaded is not null)
                {
                    return loaded;
                }
            }

            // 迁移:新位置没有但旧 Roaming 位置有,则读入并落盘到新位置
            if (File.Exists(LegacyFilePath) &&
                !string.Equals(Path.GetDirectoryName(LegacyFilePath), Dir, StringComparison.OrdinalIgnoreCase))
            {
                var migrated = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(LegacyFilePath));
                if (migrated is not null)
                {
                    Save(migrated);
                    return migrated;
                }
            }
        }
        catch (Exception)
        {
            // 配置损坏时回退默认值,不阻塞启动
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        var dir = Dir;
        Directory.CreateDirectory(dir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
