using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using EnvManager.Core.Environment;
using EnvManager.Core.Settings;

namespace EnvManager.App.Services;

/// <summary>
/// 诊断包:应用/系统信息 + 设置(不含变量值)+ Path 体检统计 + 最近日志,打包为 zip。
/// 绝不写入任何环境变量的原始值,仅统计与脱敏信息。
/// </summary>
public static class DiagnosticsPackage
{
    private const long LogTailLimit = 2 * 1024 * 1024;

    public static void Build(Stream output, InteractiveUserResult user, IEnvironmentRepository repository)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        AddText(zip, "info.txt", BuildInfo(user));
        AddText(zip, "settings.json", ReadSettingsMasked());
        AddText(zip, "path-issues.txt", BuildPathIssues(user, repository));
        AddRecentLogs(zip);
    }

    private static string BuildInfo(InteractiveUserResult user)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"EnvManager 版本: {typeof(App).Assembly.GetName().Version}");
        sb.AppendLine($"运行时: {System.Environment.Version}");
        sb.AppendLine($"操作系统: {System.Environment.OSVersion}");
        sb.AppendLine($"64 位系统: {Environment.Is64BitOperatingSystem};64 位进程: {Environment.Is64BitProcess}");
        sb.AppendLine($"机器名: {System.Environment.MachineName};处理器数: {System.Environment.ProcessorCount}");
        sb.AppendLine($"进程账户: {user.ProcessAccount}");
        sb.AppendLine($"交互用户: {(user.Success ? user.Account : "(识别失败)")} SID={user.Sid} 会话={user.SessionId}");
        sb.AppendLine($"同账户: {user.IsSameAsProcessUser};错误: {user.Error ?? "-"}");
        sb.AppendLine($"日志目录: {App.LogDirectory}");
        var commonData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData);
        sb.AppendLine($"公共数据目录: {Path.Combine(commonData, "EnvManager")}");
        sb.AppendLine($"生成时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        return sb.ToString();
    }

    /// <summary>settings.json 原样附带(该文件设计上不含任何变量值),仅确保不泄露。</summary>
    private static string ReadSettingsMasked()
    {
        var s = SettingsStore.Load();
        var sb = new StringBuilder();
        sb.AppendLine($"Theme: {s.Theme}");
        sb.AppendLine($"Language: {s.Language}");
        sb.AppendLine($"NodeMirrorBase: {s.NodeMirrorBase ?? "(官方)"}");
        sb.AppendLine($"MavenMirrorBase: {s.MavenMirrorBase ?? "(官方)"}");
        sb.AppendLine($"Favorites: {s.Favorites.Count} 个(名称略)");
        return sb.ToString();
    }

    private static string BuildPathIssues(InteractiveUserResult user, IEnvironmentRepository repository)
    {
        IReadOnlyList<EnvVarEntry> system;
        IReadOnlyList<EnvVarEntry> userVars = [];
        try
        {
            system = repository.ReadSystemVariables();
        }
        catch (Exception ex)
        {
            return $"读取系统变量失败: {ex.Message}";
        }

        if (user.Success && user.Sid is not null)
        {
            try
            {
                userVars = repository.ReadUserVariables(user.Sid);
            }
            catch
            {
                // 用户配置不可用时仅诊断系统 Path
            }
        }

        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in system) vars[e.Name] = e.RawValue;
        foreach (var e in userVars) vars[e.Name] = e.RawValue;

        var sysPath = system.FirstOrDefault(e => string.Equals(e.Name, "Path", StringComparison.OrdinalIgnoreCase));
        var usrPath = userVars.FirstOrDefault(e => string.Equals(e.Name, "Path", StringComparison.OrdinalIgnoreCase));
        var lookup = (Func<string, string?>)(name => vars.GetValueOrDefault(name));
        var diags = PathAnalyzer.Analyze(
            PathParser.Split(sysPath?.RawValue), PathParser.Split(usrPath?.RawValue), lookup, CheckExists);

        var sb = new StringBuilder();
        sb.AppendLine($"系统 Path 条目: {PathParser.Split(sysPath?.RawValue).Count};用户 Path 条目: {PathParser.Split(usrPath?.RawValue).Count}");
        sb.AppendLine("问题统计:");
        foreach (var g in diags.Where(d => d.Issue != PathIssue.Ok)
                     .GroupBy(d => d.Issue).OrderBy(g => g.Key))
        {
            sb.AppendLine($"  {g.Key}: {g.Count()}");
        }

        sb.AppendLine();
        sb.AppendLine("问题明细(仅路径,不含其他变量值):");
        foreach (var d in diags.Where(d => d.Issue != PathIssue.Ok).Take(200))
        {
            sb.AppendLine($"  [{d.Scope} #{d.Index}] {d.Issue}: {d.Raw}");
        }

        return sb.ToString();
    }

    /// <summary>存在性检查带 1.5s 超时:网络目录标记为不确定,不阻塞诊断。</summary>
    private static bool? CheckExists(string path)
    {
        try
        {
            var t = System.Threading.Tasks.Task.Run(() =>
                Directory.Exists(path) || File.Exists(path));
            return t.Wait(1500) ? t.Result : (bool?)null;
        }
        catch
        {
            return null;
        }
    }

    private static void AddRecentLogs(ZipArchive zip)
    {
        try
        {
            if (!Directory.Exists(App.LogDirectory))
            {
                return;
            }

            var files = new DirectoryInfo(App.LogDirectory)
                .GetFiles("envmanager-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(3)
                .ToList();
            foreach (var f in files)
            {
                var entry = zip.CreateEntry($"logs/{f.Name}", CompressionLevel.Optimal);
                using var es = entry.Open();
                using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length > LogTailLimit)
                {
                    fs.Seek(-LogTailLimit, SeekOrigin.End);
                }

                fs.CopyTo(es);
            }
        }
        catch (Exception ex)
        {
            AddText(zip, "logs/error.txt", $"读取日志失败: {ex.Message}");
        }
    }

    private static void AddText(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }
}
