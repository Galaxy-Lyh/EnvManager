using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace EnvManager.Core.Tools;

/// <summary>无 HOME 约定的普通工具:PATH 查找 → 常见目录中的可执行文件。</summary>
public sealed class SimpleToolDetector : IToolDetector
{
    private readonly string _name;
    private readonly string _exe;
    private readonly string _versionArg;
    private readonly Regex _versionRx;
    private readonly string[] _commonPatterns;

    public SimpleToolDetector(
        string key, string name, string exe, string versionArg, Regex versionRx, string[] commonPatterns)
    {
        Key = key;
        _name = name;
        _exe = exe;
        _versionArg = versionArg;
        _versionRx = versionRx;
        _commonPatterns = commonPatterns;
    }

    public string Key { get; }

    public ToolInfo Detect(ToolDetectionContext ctx)
    {
        var onPath = ToolProbe.FindOnPath(_exe, ctx);
        string? exe = onPath;
        if (exe is null)
        {
            foreach (var pattern in _commonPatterns)
            {
                exe = ToolProbe.FindInCommonRoots(pattern, ctx);
                if (exe is not null)
                {
                    break;
                }
            }
        }

        if (exe is null)
        {
            return new ToolInfo { Key = Key, Name = _name, Status = ToolStatus.NotInstalled };
        }

        var baseStatus = onPath is not null ? ToolStatus.Installed : ToolStatus.FoundNotOnPath;
        var (r, v) = ToolProbe.TryVersion(exe, [_versionArg], _versionRx, ctx);
        var status = r switch
        {
            { TimedOut: true } => ToolStatus.Timeout,
            _ when v is null => ToolStatus.CommandFailed,
            _ => baseStatus,
        };
        var detail = status switch
        {
            ToolStatus.Timeout => $"{_exe} {_versionArg} {ToolDetectionContext.VersionTimeoutMs}ms",
            ToolStatus.CommandFailed => r is null ? null : $"exit={r.ExitCode} {ToolProbe.Snippet(r.Combined)}",
            _ => null,
        };
        return new ToolInfo
        {
            Key = Key, Name = _name, Status = status, Version = v, CommandPath = exe, Detail = detail,
        };
    }
}

/// <summary>默认检测器集合(第 15/16 步)。</summary>
public static class ToolDetectors
{
    public static List<IToolDetector> CreateDefault() =>
    [
        new JavaDetector(),
        new MavenDetector(),
        new NodeDetector(),
        new SimpleToolDetector("git", "Git", "git.exe", "--version",
            new Regex(@"git version (\S+)", RegexOptions.Compiled),
            [@"Git\cmd\git.exe", @"Git\bin\git.exe"]),
        new SimpleToolDetector("mysql", "MySQL", "mysql.exe", "--version",
            // 旧版输出含 "Distrib 5.7.44",8.x/9.x 只有 "Ver 8.4.10 for Win64",两种都取版本号
            new Regex(@"(?:.*Distrib(?:ute)?|.*?Ver)\s+(\d[\w.]*)", RegexOptions.Compiled),
            [@"MySQL\MySQL Server *\bin\mysql.exe"]),
        new SimpleToolDetector("ffmpeg", "FFmpeg", "ffmpeg.exe", "-version",
            new Regex(@"ffmpeg version (\S+)", RegexOptions.Compiled),
            [@"FFmpeg*\bin\ffmpeg.exe", @"ffmpeg\ffmpeg-*\bin\ffmpeg.exe"]),
        new SimpleToolDetector("go", "Go", "go.exe", "version",
            new Regex(@"go version go(\S+)", RegexOptions.Compiled),
            [@"Go\bin\go.exe", @"golang\*\bin\go.exe", @"go\*\bin\go.exe"]),
        new SimpleToolDetector("python", "Python", "python.exe", "--version",
            new Regex(@"Python (\S+)", RegexOptions.Compiled),
            [@"Python3*\python.exe", @"Python\Python3*\python.exe", @"python\*\python.exe"]),
        new SimpleToolDetector("gradle", "Gradle", "gradle.bat", "--version",
            new Regex(@"Gradle (\d[\w.]*)", RegexOptions.Compiled),
            [@"gradle\*\bin\gradle.bat", @"Gradle\bin\gradle.bat", @"gradle\bin\gradle.bat"]),
        new SimpleToolDetector("nginx", "Nginx", "nginx.exe", "-v",
            new Regex(@"nginx version: nginx/(\S+)", RegexOptions.Compiled),
            [@"nginx*\nginx.exe", @"Nginx\*\nginx.exe"]),
    ];
}
