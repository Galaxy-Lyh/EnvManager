using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnvManager.Core.Environment;
using EnvManager.Core.Tools;
using Xunit;

namespace EnvManager.Core.Tests;

public class ToolDetectionTests
{
    private sealed class FakeFs : IFileSystemProbe
    {
        private readonly HashSet<string> _files;
        private readonly HashSet<string> _dirs;

        public FakeFs(IEnumerable<string> files, IEnumerable<string> dirs)
        {
            _files = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            _dirs = new HashSet<string>(dirs, StringComparer.OrdinalIgnoreCase);
        }

        public bool FileExists(string path) => _files.Contains(path);
        public bool DirectoryExists(string path) => _dirs.Contains(path);
        public DateTime LastWriteTime(string path) => DateTime.UtcNow;

        public IReadOnlyList<string> ListDirectories(string path) =>
            _dirs.Where(d => string.Equals(Path.GetDirectoryName(d), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                .ToList();
    }

    private sealed class FakeRunner : IProcessRunner
    {
        private readonly Dictionary<string, ProcessResult> _byFile;

        public FakeRunner(Dictionary<string, ProcessResult> byFile) => _byFile = byFile;

        public ProcessResult Run(string fileName, IReadOnlyList<string> args, int timeoutMs,
            IReadOnlyDictionary<string, string?>? env = null) =>
            _byFile.TryGetValue(fileName, out var r) ? r : new ProcessResult(false, 1, "", "no fake entry");
    }

    private static ProcessResult Ok(string stdout = "", string stderr = "") =>
        new(false, 0, stdout, stderr);

    private static ToolDetectionContext Ctx(
        Dictionary<string, string?> vars,
        IReadOnlyList<string> pathDirs,
        FakeFs fs,
        FakeRunner runner,
        IReadOnlyList<string>? commonRoots = null) => new()
        {
            LookupVar = n => vars.GetValueOrDefault(n),
            PathDirs = pathDirs,
            Fs = fs,
            Runner = runner,
            CommonRoots = commonRoots ?? [],
        };

    [Fact]
    public void Java_OnPath_Installed_VersionFromStdErr()
    {
        var ctx = Ctx(
            [], ["C:\\jdk\\bin"],
            new FakeFs(["C:\\jdk\\bin\\java.exe"], []),
            new FakeRunner(new() { ["C:\\jdk\\bin\\java.exe"] = Ok(stderr: "openjdk version \"17.0.9\" 2023-10-17\nOpenJDK Runtime Environment") }));
        var info = new JavaDetector().Detect(ctx);
        Assert.Equal(ToolStatus.Installed, info.Status);
        Assert.Equal("17.0.9", info.Version);
        Assert.Null(info.DetailKey);
    }

    [Fact]
    public void Java_HomeOnly_FoundNotOnPath()
    {
        var ctx = Ctx(
            new() { ["JAVA_HOME"] = "C:\\jdk" }, [],
            new FakeFs(["C:\\jdk\\bin\\java.exe"], ["C:\\jdk"]),
            new FakeRunner(new() { ["C:\\jdk\\bin\\java.exe"] = Ok(stderr: "java version \"1.8.0_401\"") }));
        var info = new JavaDetector().Detect(ctx);
        Assert.Equal(ToolStatus.FoundNotOnPath, info.Status);
        Assert.Equal("1.8.0_401", info.Version);
        Assert.Equal("dtReasonHomeNotOnPath", info.DetailKey);
        Assert.Equal("C:\\jdk", info.HomePath);
    }

    [Fact]
    public void Java_CommonDirScan_FoundNotOnPath()
    {
        var ctx = Ctx(
            [], [],
            new FakeFs(["C:\\PF\\Java\\jdk-17\\bin\\java.exe"], ["C:\\PF\\Java", "C:\\PF\\Java\\jdk-17"]),
            new FakeRunner(new() { ["C:\\PF\\Java\\jdk-17\\bin\\java.exe"] = Ok(stderr: "openjdk version \"17.0.9\"") }),
            ["C:\\PF"]);
        var info = new JavaDetector().Detect(ctx);
        Assert.Equal(ToolStatus.FoundNotOnPath, info.Status);
        Assert.Equal(@"C:\PF\Java\jdk-17\bin\java.exe", info.CommandPath);
    }

    [Fact]
    public void Java_NotFound()
    {
        var ctx = Ctx([], [], new FakeFs([], []), new FakeRunner(new()));
        Assert.Equal(ToolStatus.NotInstalled, new JavaDetector().Detect(ctx).Status);
    }

    [Fact]
    public void Java_Timeout_Reported()
    {
        var ctx = Ctx(
            [], ["C:\\jdk\\bin"],
            new FakeFs(["C:\\jdk\\bin\\java.exe"], []),
            new FakeRunner(new() { ["C:\\jdk\\bin\\java.exe"] = new(true, null, "", "") }));
        Assert.Equal(ToolStatus.Timeout, new JavaDetector().Detect(ctx).Status);
    }

    [Fact]
    public void Maven_OnPath_Installed()
    {
        var ctx = Ctx(
            [], ["C:\\mvn\\bin"],
            new FakeFs(["C:\\mvn\\bin\\mvn.cmd"], []),
            new FakeRunner(new() { ["C:\\mvn\\bin\\mvn.cmd"] = Ok(stdout: "Apache Maven 3.9.6 (bcacc69)") }));
        var info = new MavenDetector().Detect(ctx);
        Assert.Equal(ToolStatus.Installed, info.Status);
        Assert.Equal("3.9.6", info.Version);
    }

    [Fact]
    public void Node_OnPath_Installed()
    {
        var ctx = Ctx(
            [], ["C:\\nodejs"],
            new FakeFs(["C:\\nodejs\\node.exe"], ["C:\\nodejs"]),
            new FakeRunner(new() { ["C:\\nodejs\\node.exe"] = Ok(stdout: "v20.11.0") }));
        var info = new NodeDetector().Detect(ctx);
        Assert.Equal(ToolStatus.Installed, info.Status);
        Assert.Equal("20.11.0", info.Version);
    }

    [Fact]
    public void Node_CommandFails_Reported()
    {
        var ctx = Ctx(
            [], ["C:\\nodejs"],
            new FakeFs(["C:\\nodejs\\node.exe"], ["C:\\nodejs"]),
            new FakeRunner(new())); // 无 fake 条目 → exit 1
        var info = new NodeDetector().Detect(ctx);
        Assert.Equal(ToolStatus.CommandFailed, info.Status);
        Assert.NotNull(info.Detail);
    }

    [Fact]
    public void Git_OnPath_Installed()
    {
        var detector = ToolDetectors.CreateDefault().First(d => d.Key == "git");
        var ctx = Ctx(
            [], ["C:\\Program Files\\Git\\cmd"],
            new FakeFs(["C:\\Program Files\\Git\\cmd\\git.exe"], []),
            new FakeRunner(new() { ["C:\\Program Files\\Git\\cmd\\git.exe"] = Ok(stdout: "git version 2.43.0.windows.1") }));
        var info = detector.Detect(ctx);
        Assert.Equal(ToolStatus.Installed, info.Status);
        Assert.Equal("2.43.0.windows.1", info.Version);
    }

    [Fact]
    public void Git_CommonDir_FoundNotOnPath()
    {
        var detector = ToolDetectors.CreateDefault().First(d => d.Key == "git");
        var ctx = Ctx(
            [], [],
            new FakeFs(["C:\\PF\\Git\\cmd\\git.exe"], ["C:\\PF\\Git", "C:\\PF\\Git\\cmd"]),
            new FakeRunner(new() { ["C:\\PF\\Git\\cmd\\git.exe"] = Ok(stdout: "git version 2.43.0") }),
            ["C:\\PF"]);
        Assert.Equal(ToolStatus.FoundNotOnPath, detector.Detect(ctx).Status);
    }

    [Fact]
    public void Mysql_NewFormat_VerOnly_Parsed()
    {
        // MySQL 8.x/9.x:输出无 "Distrib",仅 "Ver 8.4.10 for Win64"
        var detector = ToolDetectors.CreateDefault().First(d => d.Key == "mysql");
        var ctx = Ctx(
            [], ["C:\\mysql\\bin"],
            new FakeFs(["C:\\mysql\\bin\\mysql.exe"], []),
            new FakeRunner(new() { ["C:\\mysql\\bin\\mysql.exe"] = Ok(
                stdout: @"C:\mysql\bin\mysql.exe  Ver 8.4.10 for Win64 on x86_64 (MySQL Community Server - GPL)") }));
        var info = detector.Detect(ctx);
        Assert.Equal(ToolStatus.Installed, info.Status);
        Assert.Equal("8.4.10", info.Version);
    }

    [Fact]
    public void Mysql_OldFormat_Distrib_Preferred()
    {
        var detector = ToolDetectors.CreateDefault().First(d => d.Key == "mysql");
        var ctx = Ctx(
            [], ["C:\\mysql\\bin"],
            new FakeFs(["C:\\mysql\\bin\\mysql.exe"], []),
            new FakeRunner(new() { ["C:\\mysql\\bin\\mysql.exe"] = Ok(
                stdout: @"C:\mysql\bin\mysql.exe  Ver 14.14 Distrib 5.7.44, for Win64 (x86_64)") }));
        var info = detector.Detect(ctx);
        Assert.Equal(ToolStatus.Installed, info.Status);
        Assert.Equal("5.7.44", info.Version);
    }

    [Fact]
    public void Service_RunsAllDetectors()
    {
        var ctx = Ctx([], [], new FakeFs([], []), new FakeRunner(new()));
        var all = new ToolDetectionService().DetectAll(ctx);
        Assert.Equal(["java", "maven", "node", "git", "mysql", "ffmpeg", "go", "python", "gradle", "nginx"],
            all.Select(t => t.Key).ToList());
        Assert.All(all, t => Assert.Equal(ToolStatus.NotInstalled, t.Status));
    }

    [Fact]
    public void BuildPathDirs_SystemFirst_Dedup_SkipUnresolved()
    {
        var vars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["JH"] = @"C:\jdk" };
        var dirs = ToolDetectionContext.BuildPathDirs(
            [@"C:\Windows", @"%JH%\bin", @"%GONE%\x"],
            [@"c:\windows\", @"C:\tools"],
            n => vars.GetValueOrDefault(n));
        Assert.Equal([@"C:\Windows", @"C:\jdk\bin", @"C:\tools"], dirs);
    }
}
