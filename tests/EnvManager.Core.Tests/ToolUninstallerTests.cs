using EnvManager.Core.Install;
using EnvManager.Core.Tools;

namespace EnvManager.Core.Tests;

public class ToolUninstallerTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "envmgr-uninstall-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _toolsRoot;
    private readonly string _dlDir;

    public ToolUninstallerTests()
    {
        _toolsRoot = Path.Combine(_tmp, "Tools");
        _dlDir = Path.Combine(_tmp, "dl");
        Directory.CreateDirectory(_toolsRoot);
        Directory.CreateDirectory(_dlDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static ToolSpec NodeSpec() => new()
    {
        Key = "node", Name = "Node.js", HomeVar = "NODE_HOME",
        ExeName = "node.exe", ExeRelPath = "node.exe",
        VersionArg = "--version", VersionPattern = @"v(\S+)",
        ScanPatterns = [@"nodejs"],
    };

    private ToolUninstaller CreateUninstaller()
        => new(new ToolInstaller(new HttpClient(), _toolsRoot, _dlDir), [_dlDir]);

    [Fact]
    public void DefaultCacheDirs_PerToolMapping()
    {
        string? Env(string name) => name switch
        {
            "LOCALAPPDATA" => @"C:\u\AppData\Local",
            "USERPROFILE" => @"C:\u",
            _ => null,
        };

        Assert.Equal([@"C:\u\AppData\Local\npm-cache"],
            ToolUninstaller.DefaultCacheDirs("node", Env));
        Assert.Equal([@"C:\u\AppData\Local\go-build", @"C:\u\go\pkg\mod"],
            ToolUninstaller.DefaultCacheDirs("go", Env));
        Assert.Equal([@"C:\u\.gradle\caches"],
            ToolUninstaller.DefaultCacheDirs("gradle", Env));
        Assert.Equal([@"C:\u\AppData\Local\pip\Cache"],
            ToolUninstaller.DefaultCacheDirs("python", Env));
        Assert.Empty(ToolUninstaller.DefaultCacheDirs("java", Env));
        // 系统目录变量缺失时跳过,不产生相对垃圾路径
        Assert.Empty(ToolUninstaller.DefaultCacheDirs("node", _ => null));
    }

    [Fact]
    public void PackageFiles_MatchesUrlFileNameAndPart()
    {
        var zip = Path.Combine(_dlDir, "OpenJDK17.zip");
        var part = zip + ".part";
        File.WriteAllText(zip, "x");
        File.WriteAllText(part, "y");
        File.WriteAllText(Path.Combine(_dlDir, "unrelated.txt"), "z");

        var entry = new ManagedToolEntry
        {
            ToolKey = "java", Version = "17.0.1", Root = _toolsRoot,
            Url = "https://example.com/path/OpenJDK17.zip?query=1", InstalledAtUtc = DateTimeOffset.UtcNow,
        };
        var found = CreateUninstaller().PackageFiles(entry);
        Assert.Equal([zip, part], found);

        Assert.Empty(CreateUninstaller().PackageFiles(null));
        Assert.Empty(CreateUninstaller().PackageFiles(new ManagedToolEntry
        {
            ToolKey = "java", Version = "17.0.1", Root = _toolsRoot,
            Url = null, InstalledAtUtc = DateTimeOffset.UtcNow,
        }));
    }

    [Fact]
    public void Uninstall_RemovesDirManifestPackagesAndCaches()
    {
        // 用 node 作样例:DefaultCacheDirs 有 %LOCALAPPDATA%\npm-cache,可验证可选缓存清理
        var spec = NodeSpec();
        var root = Path.Combine(_toolsRoot, "node", "22.11.0");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        File.WriteAllText(Path.Combine(root, "bin", "java.exe"), "junk-bytes");

        var zip = Path.Combine(_dlDir, "OpenJDK17.zip");
        File.WriteAllText(zip, "package");

        var localAppData = Path.Combine(_tmp, "Local");
        var cacheDir = Path.Combine(localAppData, "npm-cache");
        Directory.CreateDirectory(cacheDir);
        File.WriteAllText(Path.Combine(cacheDir, "junk"), "c");

        var installer = new ToolInstaller(new HttpClient(), _toolsRoot, _dlDir);
        var manifest = ManagedToolManifest.Load(installer.ManifestPath);
        manifest.Add(new ManagedToolEntry
        {
            ToolKey = "java", Version = "17.0.1", Root = root,
            Url = "https://example.com/OpenJDK17.zip", InstalledAtUtc = DateTimeOffset.UtcNow,
        });
        manifest.Save(installer.ManifestPath);

        var uninstaller = new ToolUninstaller(installer, [_dlDir]);
        Assert.True(uninstaller.IsUninstallable(root));

        var report = uninstaller.Uninstall(spec, root, cleanCache: true,
            name => name == "LOCALAPPDATA" ? localAppData : null, silentUninstallCommand: null);

        Assert.False(Directory.Exists(root));
        Assert.False(File.Exists(zip));
        Assert.False(Directory.Exists(cacheDir));
        Assert.Equal([zip], report.RemovedPackages);
        Assert.Equal([cacheDir], report.RemovedCaches);
        Assert.Empty(report.CacheFailures);
        Assert.True(report.FreedBytes > 0);
        Assert.Null(ManagedToolManifest.Load(installer.ManifestPath).Find(root));
    }

    [Fact]
    public void Uninstall_SkipsCacheWhenNotRequested_AndRejectsUnmanaged()
    {
        var spec = NodeSpec();
        var root = Path.Combine(_toolsRoot, "node", "22.12.0");
        Directory.CreateDirectory(root);
        var localAppData = Path.Combine(_tmp, "Local2");
        var cacheDir = Path.Combine(localAppData, "npm-cache");
        Directory.CreateDirectory(cacheDir);

        var installer = new ToolInstaller(new HttpClient(), _toolsRoot, _dlDir);
        var uninstaller = new ToolUninstaller(installer, [_dlDir]);
        var report = uninstaller.Uninstall(spec, root, cleanCache: false,
            name => name == "LOCALAPPDATA" ? localAppData : null, null);
        Assert.Empty(report.RemovedCaches);
        Assert.True(Directory.Exists(cacheDir));
        Assert.False(uninstaller.IsUninstallable(@"C:\Users\me\jdk"));
        Assert.Throws<InstallException>(() => uninstaller.Uninstall(spec, @"C:\Users\me\jdk",
            false, _ => null, null));
    }

    [Fact]
    public void Uninstall_ManagedByManifestEntry_OutsideToolsRoot()
    {
        // Git 静默安装落在 Program Files\Git(不在受管根内),但清单有登记 → 允许卸载
        var spec = new ToolSpec
        {
            Key = "git", Name = "Git", HomeVar = "GIT_HOME",
            ExeName = "git.exe", ExeRelPath = @"cmd\git.exe",
            VersionArg = "--version", VersionPattern = @"git version (\S+)",
            ScanPatterns = [@"Git"],
        };
        var root = Path.Combine(_tmp, "Git");
        Directory.CreateDirectory(root);

        var installer = new ToolInstaller(new HttpClient(), _toolsRoot, _dlDir);
        var manifest = ManagedToolManifest.Load(installer.ManifestPath);
        manifest.Add(new ManagedToolEntry
        {
            ToolKey = "git", Version = "2.47", Root = root, InstalledAtUtc = DateTimeOffset.UtcNow,
        });
        manifest.Save(installer.ManifestPath);

        var uninstaller = new ToolUninstaller(installer, [_dlDir]);
        Assert.True(uninstaller.IsUninstallable(root));
        uninstaller.Uninstall(spec, root, false, _ => null, null);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void FindProcessesUsing_EmptyForIdleDir_AndSkipsSelf()
    {
        // 空临时目录没有进程在其中运行;测试宿主进程自身也不应被误报
        var blockers = ToolUninstaller.FindProcessesUsing(_tmp);
        Assert.Empty(blockers);
        Assert.DoesNotContain(blockers, b => b.Id == System.Environment.ProcessId);
        Assert.Equal(0, ToolUninstaller.KillProcesses(blockers));
    }

    [Fact]
    public void SplitCommand_HandlesQuotedAndBareForms()
    {
        var (exe, args) = ToolUninstaller.SplitCommand(@"""C:\Program Files\Git\unins000.exe"" /SILENT");
        Assert.Equal(@"C:\Program Files\Git\unins000.exe", exe);
        Assert.Equal("/SILENT", args);

        (exe, args) = ToolUninstaller.SplitCommand(@"C:\x\unins000.exe /VERYSILENT /NORESTART");
        Assert.Equal(@"C:\x\unins000.exe", exe);
        Assert.Equal("/VERYSILENT /NORESTART", args);

        (exe, args) = ToolUninstaller.SplitCommand(@"C:\a b\tool.exe");
        Assert.Equal(@"C:\a b\tool.exe", exe);
        Assert.Equal("", args);
    }

    [Fact]
    public void BuildSilentArgs_AppendsQuietFlags()
    {
        Assert.Equal("/SILENT /NORESTART /SUPPRESSMSGBOXES",
            ToolUninstaller.BuildSilentArgs("unins000.exe", ""));
        Assert.Equal("/VERYSILENT",
            ToolUninstaller.BuildSilentArgs("unins000.exe", "/VERYSILENT"));
        Assert.Equal("/X{GUID} /quiet /norestart",
            ToolUninstaller.BuildSilentArgs("msiexec.exe", "/X{GUID}"));
        Assert.Equal("/X{GUID} /quiet",
            ToolUninstaller.BuildSilentArgs("msiexec.exe", "/X{GUID} /quiet"));
    }
}
