using System.IO.Compression;
using System.Text;
using EnvManager.Core.Install;
using EnvManager.Core.Tools;

namespace EnvManager.Core.Tests;

public class InstallTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "envmgr-install-test-" + Guid.NewGuid().ToString("N"));

    public InstallTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    // ---------- Adoptium ----------

    [Fact]
    public void Adoptium_Parse_ExtractsZipReleasesWithChecksum()
    {
        const string json = """
        [
          {"release_name":"jdk-17.0.13+11","version":{"semver":"17.0.13+11"},
           "binary":{"package":{"checksum":"AA11","link":"https://gh/x/OpenJDK17U-jdk_x64_windows_hotspot_17.0.13_11.zip","name":"OpenJDK17U-jdk_x64_windows_hotspot_17.0.13_11.zip","size":190000000}}},
          {"release_name":"jdk-21.0.5+11","version":{"semver":"21.0.5+11"},
           "binary":{"package":{"checksum":"BB22","link":"https://gh/x/OpenJDK21U-jdk_x64_windows_hotspot_21.0.5_11.zip","name":"OpenJDK21U-jdk_x64_windows_hotspot_21.0.5_11.zip","size":200000000}}},
          {"release_name":"nozip","version":{"semver":"1.0"},
           "binary":{"package":{"link":"https://gh/x/pkg.msi","name":"pkg.msi"}}}
        ]
        """;
        var list = AdoptiumFeed.Parse("java", json);
        Assert.Equal(2, list.Count);
        Assert.Equal("21.0.5+11", list[1].Version);
        Assert.Equal("BB22", list[1].Sha256Hex);
        Assert.Equal(190000000, list[0].SizeBytes);
        Assert.Equal("gh", list[0].SourceHost);
    }

    // ---------- Node ----------

    [Fact]
    public void Node_Parse_KeepsWinX64ZipsAndOfficialChecksum()
    {
        const string json = """
        [
          {"version":"v23.0.0-alpha.1","files":["win-x64"]},
          {"version":"v22.11.0","files":["win-x64","linux-x64"]},
          {"version":"v20.18.1","files":["win-arm64"]},
          {"version":"v18.20.5","files":["win-x64"]}
        ]
        """;
        var list = NodeFeed.Parse(json);
        Assert.Equal(2, list.Count);
        Assert.Equal("22.11.0", list[0].Version);
        Assert.Equal("https://nodejs.org/dist/v22.11.0/node-v22.11.0-win-x64.zip", list[0].Url);
        Assert.Equal("https://nodejs.org/dist/v22.11.0/SHASUMS256.txt", list[0].ChecksumUrl);
        Assert.Equal("node-v22.11.0-win-x64.zip", list[0].ChecksumFileName);
    }

    [Fact]
    public void Node_Mirror_OnlyReplacesDownloadUrl()
    {
        const string json = """[{"version":"v22.11.0","files":["win-x64"]}]""";
        var list = NodeFeed.Parse(json, "https://mirror.example.com/nodejs/");
        Assert.Equal("https://mirror.example.com/nodejs/v22.11.0/node-v22.11.0-win-x64.zip", list[0].Url);
        Assert.StartsWith("https://nodejs.org/dist/", list[0].ChecksumUrl!);
    }

    [Fact]
    public void Node_ParseShasums_MatchesFileName()
    {
        const string text = """
        aaa111  node-v22.11.0-arm64.msi
        bbb222  node-v22.11.0-win-x64.zip
        ccc333  node-v22.11.0-x64.msi
        """;
        Assert.Equal("bbb222", NodeFeed.ParseShasums(text, "node-v22.11.0-win-x64.zip"));
        Assert.Null(NodeFeed.ParseShasums(text, "missing.zip"));
    }

    // ---------- Maven ----------

    [Fact]
    public void Maven_ParseMetadata_FiltersThreeSeriesDescending()
    {
        const string xml = """
        <metadata>
          <versioning>
            <versions>
              <version>2.2.1</version>
              <version>3.8.8</version>
              <version>3.9.9</version>
              <version>3.9.10</version>
              <version>4.0.0-rc-1</version>
            </versions>
          </versioning>
        </metadata>
        """;
        var list = MavenFeed.ParseMetadata(xml);
        Assert.Equal(["3.9.10", "3.9.9", "3.8.8"], list.Select(r => r.Version).ToArray());
        Assert.Equal("https://dlcdn.apache.org/maven/maven-3/3.9.10/binaries/apache-maven-3.9.10-bin.zip", list[0].Url);
        Assert.EndsWith(".sha512", list[0].ChecksumUrl!);
        Assert.Equal("sha512", list[0].ChecksumAlgo);
    }

    [Fact]
    public void Maven_ParseMetadata_BadXmlReturnsEmpty()
    {
        Assert.Empty(MavenFeed.ParseMetadata("not xml <<"));
    }

    [Fact]
    public void Maven_ParseSha512_FirstHexToken()
    {
        Assert.Equal(new string('a', 128), MavenFeed.ParseSha512(new string('a', 128) + "  apache-maven-3.9.9-bin.zip"));
        Assert.Null(MavenFeed.ParseSha512("not a hash"));
    }

    // ---------- MirrorPolicy ----------

    [Theory]
    [InlineData("https://a.b/x/y.zip", "https://a.b/x/", "https://m.c/x", "https://m.c/x/y.zip")]
    [InlineData("https://a.b/other.zip", "https://a.b/x/", "https://m.c/x", "https://a.b/other.zip")]
    [InlineData("https://a.b/x/y.zip", "https://a.b/x/", null, "https://a.b/x/y.zip")]
    [InlineData("https://nodejs.org/dist/v1/node.zip", "https://nodejs.org/dist/", "https://mirror/n/", "https://mirror/n/v1/node.zip")]
    public void Mirror_ReplacesOnlyMatchingPrefix(string url, string official, string? mirror, string expect)
        => Assert.Equal(expect, MirrorPolicy.Apply(url, official, mirror));

    // ---------- ZipSafety ----------

    [Theory]
    [InlineData("../evil", true)]
    [InlineData("a/../../evil", true)]
    [InlineData("C:\\evil", true)]
    [InlineData("/etc/passwd", true)]
    [InlineData("\\server\\share", true)]
    [InlineData("", true)]
    [InlineData("normal/file.txt", false)]
    [InlineData("a..b/c", false)]
    [InlineData("dir/", false)]
    public void ZipSafety_EntryNameChecks(string name, bool unsafeExpected)
        => Assert.Equal(unsafeExpected, ZipSafety.IsUnsafeEntryName(name));

    [Fact]
    public void ZipSafety_IsWithin()
    {
        Assert.True(ZipSafety.IsWithin(@"C:\t\root", @"C:\t\root\a.txt"));
        Assert.False(ZipSafety.IsWithin(@"C:\t\root", @"C:\t\root"));
        Assert.False(ZipSafety.IsWithin(@"C:\t\root", @"C:\t\root2\a.txt"));
    }

    // ---------- Sanitize ----------

    [Theory]
    [InlineData("17.0.13+11", "17.0.13+11")]
    [InlineData("22.11.0", "22.11.0")]
    [InlineData("a<b>c:d", "a_b_c_d")]
    [InlineData("..", "unknown")]
    public void Sanitize_MakesSafeDirName(string input, string expect)
        => Assert.Equal(expect, ToolInstaller.Sanitize(input));

    // ---------- Manifest ----------

    [Fact]
    public void Manifest_RoundTrip_AndDedup()
    {
        var path = Path.Combine(_tmp, "manifest.json");
        var m = ManagedToolManifest.Load(path);
        m.Add(new ManagedToolEntry { ToolKey = "java", Version = "17.0.1", Root = @"C:\t\java\17.0.1", InstalledAtUtc = DateTimeOffset.UtcNow });
        m.Add(new ManagedToolEntry { ToolKey = "java", Version = "17.0.1", Root = @"C:\t\java\17.0.1\", InstalledAtUtc = DateTimeOffset.UtcNow });
        m.Save(path);

        var re = ManagedToolManifest.Load(path);
        Assert.Single(re.Entries);
        Assert.True(re.Remove(@"C:\t\java\17.0.1"));
        Assert.Empty(re.Entries);
    }

    [Fact]
    public void Manifest_CorruptFile_LoadsEmpty()
    {
        var path = Path.Combine(_tmp, "bad.json");
        File.WriteAllText(path, "{ not json");
        Assert.Empty(ManagedToolManifest.Load(path).Entries);
    }

    // ---------- ExtractSafe ----------

    private static string MakeZip(string dir, params (string Name, string Content)[] entries)
    {
        var zip = Path.Combine(dir, "pkg.zip");
        using var fs = File.Create(zip);
        using var a = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var e = a.CreateEntry(name);
            using var w = new StreamWriter(e.Open(), Encoding.UTF8);
            w.Write(content);
        }

        return zip;
    }

    // 测试内安装统一落临时 tools 根:去掉标准目录布局(InstallBase 会指向真实 Program Files)
    private static ToolSpec JavaSpec() => ToolCatalog.Switchable.First(s => s.Key == "java") with { InstallBase = null };

    [Fact]
    public void ExtractSafe_RejectsSlipEntry()
    {
        var zip = MakeZip(_tmp, ("../escaped.txt", "x"));
        var ex = Assert.Throws<PackageStructureException>(() =>
            ToolInstaller.ExtractSafe(zip, Path.Combine(_tmp, "out1")));
        Assert.Contains("不安全路径", ex.Message);
    }

    [Fact]
    public void ExtractSafe_ExtractsNormalEntries()
    {
        var zip = MakeZip(_tmp, ("root/bin/java.exe", "MZ"), ("root/README", "hi"));
        var outDir = Path.Combine(_tmp, "out2");
        ToolInstaller.ExtractSafe(zip, outDir);
        Assert.True(File.Exists(Path.Combine(outDir, "root", "bin", "java.exe")));
    }

    [Fact]
    public async Task Installer_TargetExists_Throws()
    {
        var tools = Path.Combine(_tmp, "tools");
        Directory.CreateDirectory(Path.Combine(tools, "java", "17.0.1"));
        var installer = new ToolInstaller(new HttpClient(), tools, Path.Combine(_tmp, "dl"));
        var release = new RemoteRelease
        {
            ToolKey = "java", Version = "17.0.1", Url = "https://x/y.zip", FileName = "y.zip",
            Sha256Hex = "aa",
        };
        await Assert.ThrowsAsync<TargetExistsException>(async () =>
            await installer.InstallAsync(release, JavaSpec(), new Progress<InstallProgress>(_ => { }), default));
    }

    [Fact]
    public async Task Installer_UnderSingleThreadedSyncContext_CompletesWithoutDeadlock()
    {
        // 回归:下载完成后在 UI 同步上下文里同步阻塞等哈希会永久死锁(界面卡死)。
        // 用单线程泵上下文模拟 WPF UI 线程,InstallAsync 必须在超时前完成。
        var zip = MakeZip(_tmp, ("root/bin/java.exe", "MZ"), ("root/README", "hi"));
        var bytes = File.ReadAllBytes(zip);
        var sha = await HashUtil.Sha256FileAsync(zip, CancellationToken.None);
        var http = new HttpClient(new StubZipHandler(bytes));
        var tools = Path.Combine(_tmp, "tools-pump");
        var dl = Path.Combine(_tmp, "dl-pump");
        var installer = new ToolInstaller(http, tools, dl);
        var release = new RemoteRelease
        {
            ToolKey = "java", Version = "9.9.9", Url = "https://x/y.zip", FileName = "y.zip",
            Sha256Hex = sha,
        };

        Exception? error = null;
        var done = new ManualResetEventSlim();
        var ctx = new PumpContext();
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(ctx);
            try
            {
                var t = installer.InstallAsync(release, JavaSpec(),
                    new Progress<InstallProgress>(_ => { }), CancellationToken.None, dl);
                ctx.RunLoop(t, 15000);
                t.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        });
        thread.IsBackground = true;
        thread.Start();
        Assert.True(done.Wait(TimeSpan.FromSeconds(25)), "InstallAsync 在单线程同步上下文中未完成(疑似死锁)");
        Assert.Null(error);
        Assert.True(File.Exists(Path.Combine(tools, "java", "9.9.9", "bin", "java.exe")));
    }

    private sealed class StubZipHandler : HttpMessageHandler
    {
        private readonly byte[] _zip;
        public StubZipHandler(byte[] zip) => _zip = zip;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_zip),
            });
    }

    private sealed class PumpContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback D, object? S)> _q = new();

        public override void Post(SendOrPostCallback d, object? state) => _q.Add((d, state));

        public override SynchronizationContext CreateCopy() => this;

        public void RunLoop(Task until, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!until.IsCompleted)
            {
                if (sw.ElapsedMilliseconds > timeoutMs)
                {
                    throw new TimeoutException("任务在单线程同步上下文中未完成(sync-over-async 死锁)");
                }

                try
                {
                    if (_q.TryTake(out var item, 50))
                    {
                        item.D(item.S);
                    }
                }
                catch (InvalidOperationException)
                {
                    break;
                }
            }
        }
    }

    [Fact]
    public void Installer_IsManagedRoot_Guards()
    {
        var installer = new ToolInstaller(new HttpClient(), @"C:\pd\EnvManager\Tools", @"C:\pd\EnvManager\dl");
        Assert.True(installer.IsManagedRoot(@"C:\pd\EnvManager\Tools\java\17"));
        Assert.False(installer.IsManagedRoot(@"C:\Users\me\jdk"));
    }

    [Fact]
    public void SemverDesc_SortsCorrectly()
    {
        var list = new List<RemoteRelease>
        {
            new() { ToolKey = "java", Version = "17.0.13+11", Url = "u", FileName = "f" },
            new() { ToolKey = "java", Version = "21.0.5+11", Url = "u", FileName = "f" },
            new() { ToolKey = "java", Version = "25.0.1+8", Url = "u", FileName = "f" },
        };
        list.Sort((a, b) => ReleaseService.CompareSemverDesc(a.Version, b.Version));
        Assert.Equal(["25.0.1+8", "21.0.5+11", "17.0.13+11"], list.Select(r => r.Version).ToArray());
    }
}
