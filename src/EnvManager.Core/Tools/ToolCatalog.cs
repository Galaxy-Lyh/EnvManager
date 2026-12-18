using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using EnvManager.Core.Environment;

namespace EnvManager.Core.Tools;

/// <summary>可切换工具的静态描述(版本管理页使用)。</summary>
public sealed record ToolSpec
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required string HomeVar { get; init; }
    public required string ExeName { get; init; }
    /// <summary>相对根目录的可执行文件路径(bin\java.exe 或 node.exe)。</summary>
    public required string ExeRelPath { get; init; }
    public required string VersionArg { get; init; }
    public required string VersionPattern { get; init; }
    /// <summary>常见安装根目录下扫描安装版本的模式(目录,含 * 通配)。</summary>
    public required string[] ScanPatterns { get; init; }
    /// <summary>exe 安装器静默参数模板(占位符 {dir}=受管安装根);null 用 Inno Setup 默认参数。</summary>
    public string[]? SilentInstallArgs { get; init; }
    /// <summary>标准安装根目录(支持 %ProgramFiles% 占位);null = 继续装 EnvManager\Tools 受管目录。</summary>
    public string? InstallBase { get; init; }
    /// <summary>版本子目录名前缀(如 java 用 "jdk-",匹配 Java\jdk* 扫描模式)。</summary>
    public string DirPrefix { get; init; } = "";

    public string ExePath(string root) => root.TrimEnd('\\') + "\\" + ExeRelPath;

    public string BinDir(string root)
    {
        var sub = Path.GetDirectoryName(ExeRelPath);
        return string.IsNullOrEmpty(sub) ? root.TrimEnd('\\') : root.TrimEnd('\\') + "\\" + sub;
    }
}

public static class ToolCatalog
{
    public static IReadOnlyList<ToolSpec> Switchable { get; } =
    [
        new ToolSpec
        {
            Key = "java", Name = "Java", HomeVar = "JAVA_HOME",
            ExeName = "java.exe", ExeRelPath = @"bin\java.exe",
            VersionArg = "-version", VersionPattern = @"(?:openjdk|java) version ""([^""]+)""",
            ScanPatterns =
            [
                @"Java\jdk*", @"Eclipse Adoptium\jdk*", @"Microsoft\jdk*",
                @"Zulu\zulu*", @"Amazon Corretto\jdk*", @"BellSoft\LibericaJDK*", @"java\*",
            ],
            InstallBase = @"%ProgramFiles%\Java", DirPrefix = "jdk-",
        },
        new ToolSpec
        {
            Key = "maven", Name = "Maven", HomeVar = "MAVEN_HOME",
            ExeName = "mvn.cmd", ExeRelPath = @"bin\mvn.cmd",
            VersionArg = "--version", VersionPattern = @"Apache Maven ([\w.\-]+)",
            ScanPatterns = [@"apache-maven*", @"maven\apache-maven*", @"maven\*"],
            InstallBase = @"%ProgramFiles%\Maven",
        },
        new ToolSpec
        {
            Key = "node", Name = "Node.js", HomeVar = "NODE_HOME",
            ExeName = "node.exe", ExeRelPath = "node.exe",
            VersionArg = "--version", VersionPattern = @"v(\d+\.\d+\.\d+[\w.\-]*)",
            ScanPatterns = [@"nodejs", @"nodejs\*", @"node\*"],
            InstallBase = @"%ProgramFiles%\nodejs",
        },
        new ToolSpec
        {
            Key = "go", Name = "Go", HomeVar = "GOROOT",
            ExeName = "go.exe", ExeRelPath = @"bin\go.exe",
            VersionArg = "version", VersionPattern = @"go version go(\S+)",
            ScanPatterns = [@"Go", @"golang\*", @"go\*"],
            InstallBase = @"%ProgramFiles%\Go",
        },
        new ToolSpec
        {
            Key = "python", Name = "Python", HomeVar = "PYTHON_HOME",
            ExeName = "python.exe", ExeRelPath = "python.exe",
            VersionArg = "--version", VersionPattern = @"Python (\S+)",
            ScanPatterns = [@"Python\Python3*", @"Python3*", @"python\*"],
            InstallBase = @"%ProgramFiles%\Python",
            SilentInstallArgs =
            [
                "/quiet", "InstallAllUsers=0", "PrependPath=0", "Include_launcher=0",
                "Include_test=0", "Include_pip=1", "AssociateFiles=0", "Shortcuts=0",
                "SimpleInstall=1", "TargetDir={dir}",
            ],
        },
        new ToolSpec
        {
            Key = "gradle", Name = "Gradle", HomeVar = "GRADLE_HOME",
            ExeName = "gradle.bat", ExeRelPath = @"bin\gradle.bat",
            VersionArg = "--version", VersionPattern = @"Gradle (\d[\w.]*)",
            ScanPatterns = [@"gradle\*", @"Gradle\*"],
            InstallBase = @"%ProgramFiles%\Gradle",
        },
        new ToolSpec
        {
            Key = "nginx", Name = "Nginx", HomeVar = "NGINX_HOME",
            ExeName = "nginx.exe", ExeRelPath = "nginx.exe",
            VersionArg = "-v", VersionPattern = @"nginx version: nginx/(\S+)",
            ScanPatterns = [@"nginx*", @"Nginx\*"],
            InstallBase = @"C:\nginx",
        },
    ];

    /// <summary>以"下载安装"为主、不参与 HOME 多版本互斥切换的工具(版本管理页同样展示,可扫描/添加/移除)。</summary>
    public static IReadOnlyList<ToolSpec> Downloadable { get; } =
    [
        new ToolSpec
        {
            Key = "git", Name = "Git", HomeVar = "GIT_HOME",
            ExeName = "git.exe", ExeRelPath = @"cmd\git.exe",
            VersionArg = "--version", VersionPattern = @"git version (\S+)",
            ScanPatterns = [@"Git"],
        },
        new ToolSpec
        {
            Key = "mysql", Name = "MySQL", HomeVar = "MYSQL_HOME",
            ExeName = "mysql.exe", ExeRelPath = @"bin\mysql.exe",
            VersionArg = "--version",
            VersionPattern = @"(?:.*Distrib(?:ute)?|.*?Ver)\s+(\d[\w.]*)",
            ScanPatterns = [@"MySQL\MySQL Server *", @"mysql\*"],
            InstallBase = @"%ProgramFiles%\MySQL",
        },
        new ToolSpec
        {
            Key = "ffmpeg", Name = "FFmpeg", HomeVar = "FFMPEG_HOME",
            ExeName = "ffmpeg.exe", ExeRelPath = @"bin\ffmpeg.exe",
            VersionArg = "-version", VersionPattern = @"ffmpeg version (\S+)",
            ScanPatterns = [@"FFmpeg*", @"ffmpeg\ffmpeg-*", @"ffmpeg\*"],
        },
    ];
}

/// <summary>一个已安装的版本(根目录 + 读取到的版本号)。</summary>
public sealed record InstalledVersion
{
    public required string Root { get; init; }
    public string? Version { get; init; }
}

/// <summary>扫描常见目录 + 当前 HOME,得到已安装版本列表(按版本降序)。</summary>
public static class VersionScanner
{
    public static List<InstalledVersion> Scan(ToolSpec spec, ToolDetectionContext ctx)
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string dir)
        {
            var d = dir.TrimEnd('\\');
            if (ctx.Fs.FileExists(spec.ExePath(d)) && seen.Add(PathParser.NormalizeForCompare(d)))
            {
                roots.Add(d);
            }
        }

        foreach (var pattern in spec.ScanPatterns)
        {
            foreach (var dir in ToolProbe.MatchAll(pattern, ctx))
            {
                Add(dir);
            }
        }

        // 8.1-3:注册表卸载信息中的 InstallLocation(装在非常见目录也能发现)
        if (ctx.UninstallProbe is not null)
        {
            foreach (var dir in ctx.UninstallProbe(spec.Key))
            {
                Add(dir);
            }
        }

        var home = ctx.LookupVar(spec.HomeVar);
        if (!string.IsNullOrWhiteSpace(home))
        {
            Add(home!);
        }

        var rx = new Regex(spec.VersionPattern, RegexOptions.Compiled);
        var list = new List<InstalledVersion>();
        foreach (var root in roots)
        {
            var (_, version) = ToolProbe.TryVersion(spec.ExePath(root), [spec.VersionArg], rx, ctx);
            list.Add(new InstalledVersion { Root = root, Version = version });
        }

        list.Sort((a, b) => CompareVersionDesc(a.Version, b.Version));
        return list;
    }

    private static int CompareVersionDesc(string? a, string? b)
    {
        var va = Parse(a);
        var vb = Parse(b);
        if (va is null && vb is null)
        {
            return string.CompareOrdinal(b, a);
        }

        if (va is null)
        {
            return 1;
        }

        if (vb is null)
        {
            return -1;
        }

        return vb.CompareTo(va);
    }

    private static Version? Parse(string? v)
    {
        if (string.IsNullOrEmpty(v))
        {
            return null;
        }

        var s = v!;
        foreach (var c in new[] { '-', '+' })
        {
            var i = s.IndexOf(c);
            if (i > 0)
            {
                s = s[..i];
            }
        }

        var parts = s.Split('.');
        if (parts.Length > 0)
        {
            var us = parts[^1].IndexOf('_');
            if (us >= 0)
            {
                parts[^1] = parts[^1][..us];
            }
        }

        return Version.TryParse(string.Join(".", parts), out var ver) ? ver : null;
    }
}
