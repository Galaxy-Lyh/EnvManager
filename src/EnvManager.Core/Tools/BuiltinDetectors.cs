using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace EnvManager.Core.Tools;

/// <summary>Java:JAVA_HOME → PATH 查找 → 常见发行版目录。</summary>
public sealed class JavaDetector : IToolDetector
{
    public string Key => "java";

    private static readonly Regex VersionRx = new(
        @"(?:openjdk|java) version ""([^""]+)""", RegexOptions.Compiled);

    private static readonly string[] CommonPatterns =
    [
        @"Java\jdk*",
        @"Eclipse Adoptium\jdk*",
        @"Microsoft\jdk*",
        @"Zulu\zulu*",
        @"Amazon Corretto\jdk*",
        @"BellSoft\LibericaJDK*",
    ];

    public ToolInfo Detect(ToolDetectionContext ctx)
    {
        var homeVar = ctx.LookupVar("JAVA_HOME");
        var onPath = ToolProbe.FindOnPath("java.exe", ctx);
        var home = ToolProbe.ResolveHome(["JAVA_HOME"], @"bin\java.exe", ctx);

        if (onPath is null && home is null)
        {
            var dir = FirstCommonDir(CommonPatterns, ctx);
            if (dir is null)
            {
                return new ToolInfo
                {
                    Key = Key, Name = "Java", Status = ToolStatus.NotInstalled,
                    HomeVar = "JAVA_HOME", HomePath = homeVar,
                };
            }

            return Finish(ctx, dir + @"\bin\java.exe", ToolStatus.FoundNotOnPath, homeVar, null);
        }

        var fromPath = onPath is not null;
        var exe = onPath ?? home + @"\bin\java.exe";
        return Finish(ctx, exe,
            fromPath ? ToolStatus.Installed : ToolStatus.FoundNotOnPath,
            homeVar,
            fromPath ? null : "dtReasonHomeNotOnPath");
    }

    private static string? FirstCommonDir(string[] patterns, ToolDetectionContext ctx)
    {
        foreach (var p in patterns)
        {
            var hit = ToolProbe.FindInCommonRoots(p, ctx);
            if (hit is not null && ctx.Fs.FileExists(hit + @"\bin\java.exe"))
            {
                return hit;
            }
        }

        return null;
    }

    private ToolInfo Finish(
        ToolDetectionContext ctx, string exe, ToolStatus baseStatus, string? homeVar, string? detailKey)
    {
        var (r, v) = ToolProbe.TryVersion(exe, ["-version"], VersionRx, ctx);
        var status = r switch
        {
            { TimedOut: true } => ToolStatus.Timeout,
            _ when v is null => ToolStatus.CommandFailed,
            _ => baseStatus,
        };
        var detail = status switch
        {
            ToolStatus.Timeout => $"java -version {ToolDetectionContext.VersionTimeoutMs}ms",
            ToolStatus.CommandFailed => r is null ? null : $"exit={r.ExitCode} {ToolProbe.Snippet(r.Combined)}",
            _ => null,
        };
        return new ToolInfo
        {
            Key = Key, Name = "Java", Status = status, Version = v, CommandPath = exe,
            HomeVar = "JAVA_HOME", HomePath = homeVar, Detail = detail, DetailKey = status == baseStatus ? detailKey : null,
        };
    }
}

/// <summary>Maven:MAVEN_HOME/M2_HOME → PATH → 常见目录。</summary>
public sealed class MavenDetector : IToolDetector
{
    public string Key => "maven";

    private static readonly Regex VersionRx = new(@"Apache Maven ([\w.\-]+)", RegexOptions.Compiled);

    private static readonly string[] CommonPatterns =
    [
        @"apache-maven*",
        @"maven\apache-maven*",
    ];

    public ToolInfo Detect(ToolDetectionContext ctx)
    {
        var homeVar = ctx.LookupVar("MAVEN_HOME") ?? ctx.LookupVar("M2_HOME");
        var onPath = ToolProbe.FindOnPath("mvn.cmd", ctx) ?? ToolProbe.FindOnPath("mvn.bat", ctx);
        var home = ToolProbe.ResolveHome(["MAVEN_HOME", "M2_HOME"], @"bin\mvn.cmd", ctx);

        if (onPath is null && home is null)
        {
            string? exe = null;
            foreach (var p in CommonPatterns)
            {
                exe = ToolProbe.FindInCommonRoots(p + @"\bin\mvn.cmd", ctx);
                if (exe is not null)
                {
                    break;
                }
            }

            if (exe is null)
            {
                return new ToolInfo
                {
                    Key = Key, Name = "Maven", Status = ToolStatus.NotInstalled,
                    HomeVar = "MAVEN_HOME", HomePath = homeVar,
                };
            }

            return Finish(ctx, exe, ToolStatus.FoundNotOnPath, homeVar, null);
        }

        var fromPath = onPath is not null;
        var target = onPath ?? home + @"\bin\mvn.cmd";
        return Finish(ctx, target,
            fromPath ? ToolStatus.Installed : ToolStatus.FoundNotOnPath,
            homeVar,
            fromPath ? null : "dtReasonHomeNotOnPath");
    }

    private ToolInfo Finish(
        ToolDetectionContext ctx, string exe, ToolStatus baseStatus, string? homeVar, string? detailKey)
    {
        var (r, v) = ToolProbe.TryVersion(exe, ["--version"], VersionRx, ctx);
        var status = r switch
        {
            { TimedOut: true } => ToolStatus.Timeout,
            _ when v is null => ToolStatus.CommandFailed,
            _ => baseStatus,
        };
        var detail = status switch
        {
            ToolStatus.Timeout => $"mvn --version {ToolDetectionContext.VersionTimeoutMs}ms",
            ToolStatus.CommandFailed => r is null ? null : $"exit={r.ExitCode} {ToolProbe.Snippet(r.Combined)}",
            _ => null,
        };
        // mvn.cmd 依赖 JAVA_HOME 启动 JVM:命令失败且输出提到 JAVA_HOME 时给出可读原因,
        // 而不是把批处理报错原文甩给用户
        var javaHomeFail = status == ToolStatus.CommandFailed && r is not null
            && r.Combined.Contains("JAVA_HOME", StringComparison.OrdinalIgnoreCase);
        return new ToolInfo
        {
            Key = Key, Name = "Maven", Status = status, Version = v, CommandPath = exe,
            HomeVar = "MAVEN_HOME", HomePath = homeVar, Detail = detail,
            DetailKey = status == baseStatus ? detailKey : javaHomeFail ? "dtReasonMavenJavaHome" : null,
        };
    }
}

/// <summary>Node.js:NODE_HOME → PATH → 常见 nodejs 目录。</summary>
public sealed class NodeDetector : IToolDetector
{
    public string Key => "node";

    private static readonly Regex VersionRx = new(@"v(\d+\.\d+\.\d+[\w.\-]*)", RegexOptions.Compiled);

    public ToolInfo Detect(ToolDetectionContext ctx)
    {
        var homeVar = ctx.LookupVar("NODE_HOME");
        var onPath = ToolProbe.FindOnPath("node.exe", ctx);
        var home = ToolProbe.ResolveHome(["NODE_HOME"], @"node.exe", ctx);

        if (onPath is null && home is null)
        {
            var exe = ToolProbe.FindInCommonRoots(@"nodejs\node.exe", ctx);
            if (exe is null)
            {
                return new ToolInfo
                {
                    Key = Key, Name = "Node.js", Status = ToolStatus.NotInstalled,
                    HomeVar = "NODE_HOME", HomePath = homeVar,
                };
            }

            return Finish(ctx, exe, ToolStatus.FoundNotOnPath, homeVar, null);
        }

        var fromPath = onPath is not null;
        var target = onPath ?? home + @"\node.exe";
        return Finish(ctx, target,
            fromPath ? ToolStatus.Installed : ToolStatus.FoundNotOnPath,
            homeVar,
            fromPath ? null : "dtReasonHomeNotOnPath");
    }

    private ToolInfo Finish(
        ToolDetectionContext ctx, string exe, ToolStatus baseStatus, string? homeVar, string? detailKey)
    {
        var (r, v) = ToolProbe.TryVersion(exe, ["--version"], VersionRx, ctx);
        var status = r switch
        {
            { TimedOut: true } => ToolStatus.Timeout,
            _ when v is null => ToolStatus.CommandFailed,
            _ => baseStatus,
        };
        var detail = status switch
        {
            ToolStatus.Timeout => $"node --version {ToolDetectionContext.VersionTimeoutMs}ms",
            ToolStatus.CommandFailed => r is null ? null : $"exit={r.ExitCode} {ToolProbe.Snippet(r.Combined)}",
            _ => null,
        };
        return new ToolInfo
        {
            Key = Key, Name = "Node.js", Status = status, Version = v, CommandPath = exe,
            HomeVar = "NODE_HOME", HomePath = homeVar, Detail = detail, DetailKey = status == baseStatus ? detailKey : null,
        };
    }
}
