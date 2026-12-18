using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EnvManager.Core.Tools;

namespace EnvManager.Core.Install;

/// <summary>一次卸载的结果(供界面反馈)。</summary>
public sealed record UninstallReport(
    long FreedBytes,
    IReadOnlyList<string> RemovedPackages,
    IReadOnlyList<string> RemovedCaches,
    IReadOnlyList<string> CacheFailures);

/// <summary>占用安装目录的进程(卸载前提示并强制结束)。</summary>
public sealed record LockingProcess(int Id, string Name, string Path);

/// <summary>
/// 卸载应用内安装的工具版本:可选执行官方静默卸载命令(注册表 Quiet/UninstallString)
/// → 删除安装目录 → 清理受管清单 → 删除对应安装包(zip/exe 与 .part)→ 可选清理工具默认缓存目录。
/// 只允许卸载受管目录内或清单登记的版本;环境变量清理由调用方走事务执行。
/// </summary>
public sealed class ToolUninstaller
{
    private static readonly TimeSpan UninstallerTimeout = TimeSpan.FromMinutes(10);

    private readonly ToolInstaller _installer;
    private readonly List<string> _packageDirs;

    public ToolUninstaller(ToolInstaller installer, IEnumerable<string> packageDirs)
    {
        _installer = installer;
        _packageDirs = packageDirs
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>该目录是否由本工具安装(受管目录内或清单有登记);决定「卸载」按钮可见性。</summary>
    public bool IsUninstallable(string root) => _installer.IsManagedRoot(root) || FindEntry(root) is not null;

    /// <summary>在受管/旧受管清单中查找该根目录的安装记录(含安装包 URL)。</summary>
    public ManagedToolEntry? FindEntry(string root)
    {
        var full = Path.GetFullPath(root);
        foreach (var manifestPath in ManifestPaths())
        {
            var entry = ManagedToolManifest.Load(manifestPath).Find(full);
            if (entry is not null)
            {
                return entry;
            }
        }

        return null;
    }

    private IEnumerable<string> ManifestPaths()
    {
        yield return _installer.ManifestPath;
        if (_installer.LegacyToolsRoot is not null)
        {
            yield return Path.Combine(_installer.LegacyToolsRoot, "manifest.json");
        }
    }

    /// <summary>各工具公认的默认缓存目录(仅 npm/Go/Gradle/pip;无缓存概念的工具返回空)。
    /// envLookup 提供 LOCALAPPDATA/USERPROFILE 等系统目录变量(按交互用户解析)。</summary>
    public static IReadOnlyList<string> DefaultCacheDirs(string toolKey, Func<string, string?> envLookup)
    {
        var list = new List<string>();

        void Add(string? parent, string sub)
        {
            if (!string.IsNullOrWhiteSpace(parent))
            {
                list.Add(Path.Combine(parent!, sub));
            }
        }

        switch (toolKey)
        {
            case "node":
                Add(envLookup("LOCALAPPDATA"), @"npm-cache");
                break;
            case "go":
                Add(envLookup("LOCALAPPDATA"), @"go-build");
                Add(envLookup("USERPROFILE"), @"go\pkg\mod");
                break;
            case "gradle":
                Add(envLookup("USERPROFILE"), @".gradle\caches");
                break;
            case "python":
                Add(envLookup("LOCALAPPDATA"), @"pip\Cache");
                break;
        }

        return list;
    }

    /// <summary>清单记录 URL 对应的已下载安装包(含断点残留 .part),在各候选下载目录中查找。</summary>
    public IReadOnlyList<string> PackageFiles(ManagedToolEntry? entry)
    {
        if (entry?.Url is null)
        {
            return [];
        }

        string fileName;
        try
        {
            fileName = Path.GetFileName(new Uri(entry.Url, UriKind.Absolute).LocalPath);
        }
        catch (UriFormatException)
        {
            return [];
        }

        if (fileName.Length == 0)
        {
            return [];
        }

        var found = new List<string>();
        foreach (var dir in _packageDirs)
        {
            var file = Path.Combine(dir, fileName);
            if (File.Exists(file))
            {
                found.Add(file);
            }

            var part = file + ".part";
            if (File.Exists(part))
            {
                found.Add(part);
            }
        }

        return found;
    }

    /// <summary>可执行文件位于该安装目录下的运行中进程(32/64 位或无权限查不到主模块的跳过)。</summary>
    public static IReadOnlyList<LockingProcess> FindProcessesUsing(string root)
    {
        var prefix = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        var list = new List<LockingProcess>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var fileName = p.MainModule?.FileName;
                if (fileName is not null
                    && fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new LockingProcess(p.Id, p.ProcessName, fileName));
                }
            }
            catch (Exception)
            {
                // 无权限/位数不同:无法判定,交给删除失败路径兜底
            }
            finally
            {
                p.Dispose();
            }
        }

        return list;
    }

    /// <summary>强制结束占用进程(连子进程树);返回成功结束的个数,失败的不阻断后续删除。</summary>
    public static int KillProcesses(IEnumerable<LockingProcess> procs)
    {
        var killed = 0;
        foreach (var lp in procs)
        {
            try
            {
                using var p = Process.GetProcessById(lp.Id);
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
                killed++;
            }
            catch (Exception)
            {
                // 已自行退出或无权限
            }
        }

        return killed;
    }

    /// <summary>执行卸载。silentUninstallCommand 为注册表中的官方卸载命令(可为 null,直接删目录)。</summary>
    public UninstallReport Uninstall(
        ToolSpec spec, string root, bool cleanCache,
        Func<string, string?> envLookup, string? silentUninstallCommand)
    {
        var full = Path.GetFullPath(root);
        var entry = FindEntry(full);
        if (!_installer.IsManagedRoot(full) && entry is null)
        {
            throw new InstallException("该版本不是由 EnvManager 安装,不能从这里卸载");
        }

        // 官方安装器装的版本(Git/Python)优先静默卸载,顺带清掉注册表登记与快捷方式;
        // 失败不阻断,后面仍会删除残留目录
        if (silentUninstallCommand is not null)
        {
            TryRunSilent(silentUninstallCommand);
        }

        long freed = 0;
        if (Directory.Exists(full))
        {
            freed += DirSize(full);
            // 强杀进程后文件句柄释放有延迟,重试几次再报错
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Delete(full, recursive: true);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5)
                {
                    System.Threading.Thread.Sleep(400 * attempt);
                }
            }

            if (Directory.Exists(full))
            {
                throw new InstallException($"目录仍被占用,删除失败:{full}");
            }
        }

        foreach (var manifestPath in ManifestPaths())
        {
            var manifest = ManagedToolManifest.Load(manifestPath);
            if (manifest.Remove(full))
            {
                manifest.Save(manifestPath);
            }
        }

        var packages = new List<string>();
        foreach (var file in PackageFiles(entry))
        {
            try
            {
                freed += new FileInfo(file).Length;
                File.Delete(file);
                packages.Add(file);
            }
            catch (Exception)
            {
                // 安装包被占用等清理失败不影响卸载结果
            }
        }

        var caches = new List<string>();
        var failures = new List<string>();
        if (cleanCache)
        {
            foreach (var dir in DefaultCacheDirs(spec.Key, envLookup))
            {
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                try
                {
                    freed += DirSize(dir);
                    Directory.Delete(dir, recursive: true);
                    caches.Add(dir);
                }
                catch (Exception)
                {
                    failures.Add(dir);
                }
            }
        }

        return new UninstallReport(freed, packages, caches, failures);
    }

    /// <summary>拆分注册表卸载命令为 exe + 参数(Inno/NSIS 带引号路径与 msiexec 裸命令两种形态)。</summary>
    public static (string? Exe, string Args) SplitCommand(string commandLine)
    {
        var cmd = commandLine.Trim();
        if (cmd.Length == 0)
        {
            return (null, "");
        }

        if (cmd[0] == '"')
        {
            var end = cmd.IndexOf('"', 1);
            if (end > 1)
            {
                return (cmd[1..end], cmd[(end + 1)..].Trim());
            }
        }

        var m = Regex.Match(cmd, @"^(.*?\.exe)(\s+.*|)$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            return (m.Groups[1].Value, m.Groups[2].Value.Trim());
        }

        var sp = cmd.IndexOf(' ');
        return sp < 0 ? (cmd, "") : (cmd[..sp], cmd[(sp + 1)..].Trim());
    }

    /// <summary>按卸载器类型补静默参数:msiexec 用 /quiet /norestart,Inno/NSIS 用 /SILENT 系列。</summary>
    public static string BuildSilentArgs(string exeName, string args)
    {
        if (exeName.StartsWith("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            return args.Contains("/quiet", StringComparison.OrdinalIgnoreCase)
                ? args
                : args + " /quiet /norestart";
        }

        // Inno/NSIS 类卸载器
        if (args.Contains("/SILENT", StringComparison.OrdinalIgnoreCase)
            || args.Contains("/VERYSILENT", StringComparison.OrdinalIgnoreCase))
        {
            return args;
        }

        return (args + " /SILENT /NORESTART /SUPPRESSMSGBOXES").Trim();
    }

    private static void TryRunSilent(string commandLine)
    {
        try
        {
            var (exe, args) = SplitCommand(commandLine);
            if (exe is null)
            {
                return;
            }

            if (Path.IsPathRooted(exe) && !File.Exists(exe))
            {
                return;
            }

            var psi = new ProcessStartInfo(exe, BuildSilentArgs(Path.GetFileName(exe), args))
            {
                UseShellExecute = false,
            };
            using var p = Process.Start(psi);
            if (p is not null && !p.WaitForExit(UninstallerTimeout))
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // 已退出的竞态
                }
            }
        }
        catch (Exception)
        {
            // 卸载器不可用/无权限:回退为直接删除目录
        }
    }

    private static long DirSize(string dir)
    {
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(f).Length;
                }
                catch (Exception)
                {
                    // 单文件读取失败按 0 计
                }
            }
        }
        catch (Exception)
        {
            // 目录不可枚举
        }

        return total;
    }
}
