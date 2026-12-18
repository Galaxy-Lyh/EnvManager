using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace EnvManager.Windows;

/// <summary>常用软件检测结果:只判断装没装 + 大致安装位置,不负责安装与版本切换。</summary>
public sealed record CommonSoftwareInfo(
    string Key, string Name, bool Installed, string? InstallPath, string DownloadUrl);

/// <summary>
/// 常用软件检测(VS Code / Visual Studio / IntelliJ IDEA / Navicat / Apifox / Postman):
/// 常见安装目录 + 卸载注册表 DisplayName 双路匹配;下载只给官方页面链接,不做自动安装。
/// </summary>
public static class CommonSoftwareProbe
{
    private sealed record Def(
        string Key, string Name, string DownloadUrl,
        string[] DirPatterns, string[] UninstallHints);

    private static readonly Def[] Defs =
    [
        new("vscode", "VS Code", "https://code.visualstudio.com/Download",
            [
                @"%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe",
                @"%ProgramFiles%\Microsoft VS Code\Code.exe",
                @"%ProgramFiles(x86)%\Microsoft VS Code\Code.exe",
            ],
            ["Visual Studio Code"]),
        new("visualstudio", "Visual Studio", "https://visualstudio.microsoft.com/zh-hans/downloads/",
            [
                @"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe",
                @"%ProgramFiles%\Microsoft Visual Studio\2022\*\Common7\IDE\devenv.exe",
                @"%ProgramFiles(x86)%\Microsoft Visual Studio\2022\*\Common7\IDE\devenv.exe",
            ],
            ["Visual Studio Community", "Visual Studio Professional", "Visual Studio Enterprise", "Visual Studio Build Tools"]),
        new("idea", "IntelliJ IDEA", "https://www.jetbrains.com/idea/download/",
            [
                @"%ProgramFiles%\JetBrains\IntelliJ IDEA*\bin\idea64.exe",
                @"%LOCALAPPDATA%\Programs\IntelliJ IDEA*\bin\idea64.exe",
                @"%LOCALAPPDATA%\JetBrains\Toolbox\apps\IntelliJ*\ch-*\IntelliJ*\bin\idea64.exe",
            ],
            ["IntelliJ IDEA"]),
        new("navicat", "Navicat", "https://www.navicat.com.cn/download",
            [
                @"%ProgramFiles%\PremiumSoft\Navicat*\navicat.exe",
                @"%ProgramFiles(x86)%\PremiumSoft\Navicat*\navicat.exe",
            ],
            ["Navicat"]),
        new("apifox", "Apifox", "https://apifox.com/download/",
            [
                @"%LOCALAPPDATA%\Programs\apifox\Apifox.exe",
                @"%LOCALAPPDATA%\Programs\Apifox\Apifox.exe",
                @"%ProgramFiles%\Apifox\Apifox.exe",
            ],
            ["Apifox"]),
        new("postman", "Postman", "https://www.postman.com/downloads/",
            [
                @"%LOCALAPPDATA%\Postman\App\Postman.exe",
                @"%ProgramFiles%\Postman\Postman.exe",
            ],
            ["Postman"]),
    ];

    public static IReadOnlyList<CommonSoftwareInfo> Detect()
    {
        var uninstallDirs = ScanUninstallDirs();
        var list = new List<CommonSoftwareInfo>(Defs.Length);
        foreach (var d in Defs)
        {
            string? path = null;
            foreach (var pattern in d.DirPatterns)
            {
                path = ResolveFirst(pattern);
                if (path is not null)
                {
                    break;
                }
            }

            if (path is null)
            {
                // 卸载表 DisplayName 子串匹配(实际名称多带版本/后缀,如 "IntelliJ IDEA 2026.3.1")
                foreach (var hint in d.UninstallHints)
                {
                    foreach (var (name, dir) in uninstallDirs)
                    {
                        if (name.Contains(hint, StringComparison.OrdinalIgnoreCase)
                            && !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            path = dir;
                            break;
                        }
                    }

                    if (path is not null)
                    {
                        break;
                    }
                }
            }

            list.Add(new CommonSoftwareInfo(d.Key, d.Name, path is not null, path, d.DownloadUrl));
        }

        return list;
    }

    /// <summary>卸载表 DisplayName → InstallLocation(为空时回退 DisplayIcon 目录)。HKLM 双视图 + HKCU。</summary>
    private static Dictionary<string, string?> ScanUninstallDirs()
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view) in new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64),
        })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (root is null)
                {
                    continue;
                }

                foreach (var sub in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(sub);
                        var name = k?.GetValue("DisplayName") as string;
                        if (string.IsNullOrEmpty(name))
                        {
                            continue;
                        }

                        var loc = k!.GetValue("InstallLocation") as string;
                        if (string.IsNullOrWhiteSpace(loc))
                        {
                            var icon = k.GetValue("DisplayIcon") as string;
                            if (!string.IsNullOrEmpty(icon))
                            {
                                var dir = Path.GetDirectoryName(icon.Trim().TrimStart('"'));
                                loc = dir is not null && Directory.Exists(dir) ? dir : null;
                            }
                        }

                        map.TryAdd(name, loc);
                    }
                    catch (Exception)
                    {
                        // 单键异常忽略
                    }
                }
            }
            catch (Exception)
            {
                // 视图不可用忽略
            }
        }

        return map;
    }

    /// <summary>展开 %VAR% 后按通配逐段匹配,返回第一个命中的完整路径(文件存在或目录存在)。</summary>
    private static string? ResolveFirst(string pattern)
    {
        var expanded = ExpandVars(pattern);
        var parts = expanded.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return null;
        }

        var drive = Path.GetPathRoot(expanded);
        if (string.IsNullOrEmpty(drive))
        {
            return null;
        }

        var current = new List<string> { drive.TrimEnd('\\') };
        foreach (var part in parts)
        {
            var next = new List<string>();
            foreach (var dir in current)
            {
                if (!part.Contains('*'))
                {
                    var direct = Path.Combine(dir, part);
                    if (File.Exists(direct) || Directory.Exists(direct))
                    {
                        next.Add(direct);
                    }
                }
                else
                {
                    try
                    {
                        foreach (var hit in Directory.GetDirectories(dir)
                                     .Where(x => MatchWild(Path.GetFileName(x), part)))
                        {
                            next.Add(hit);
                        }
                    }
                    catch (Exception)
                    {
                        // 无权限/不存在
                    }
                }
            }

            if (next.Count == 0)
            {
                return null;
            }

            current = next;
        }

        return current.FirstOrDefault(c => File.Exists(c) || Directory.Exists(c));
    }

    private static bool MatchWild(string name, string pattern)
    {
        var rx = new System.Text.RegularExpressions.Regex(
            "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return rx.IsMatch(name);
    }

    private static string ExpandVars(string path)
    {
        foreach (var (token, folder) in new[]
        {
            ("%LOCALAPPDATA%", Environment.SpecialFolder.LocalApplicationData),
            ("%ProgramFiles%", Environment.SpecialFolder.ProgramFiles),
            ("%ProgramFiles(x86)%", Environment.SpecialFolder.ProgramFilesX86),
        })
        {
            if (path.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                var value = Environment.GetFolderPath(folder);
                // 64 位进程下 ProgramFiles(x86) 可能为空,手动推导
                if (string.IsNullOrEmpty(value)
                    && folder == Environment.SpecialFolder.ProgramFilesX86)
                {
                    value = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + " (x86)";
                }

                path = path.Replace(token, value, StringComparison.OrdinalIgnoreCase);
            }
        }

        return path;
    }
}
