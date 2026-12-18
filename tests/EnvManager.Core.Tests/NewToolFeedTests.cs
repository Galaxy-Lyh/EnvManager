using EnvManager.Core.Install;

namespace EnvManager.Core.Tests;

/// <summary>Go / Gradle / Nginx / Python 发行列表解析。</summary>
public class NewToolFeedTests
{
    private const string GoSample = """
    [
      {"version":"go1.24rc1","stable":false,"files":[{"filename":"go1.24rc1.windows-amd64.zip","os":"windows","arch":"amd64","sha256":"aa","size":100}]},
      {"version":"go1.23.4","stable":true,"files":[
        {"filename":"go1.23.4.linux-amd64.tar.gz","os":"linux","arch":"amd64","sha256":"bb","size":90},
        {"filename":"go1.23.4.windows-amd64.zip","os":"windows","arch":"amd64","sha256":"CC11","size":80}
      ]},
      {"version":"go1.22.10","stable":true,"files":[{"filename":"go1.22.10.windows-amd64.zip","os":"windows","arch":"amd64","sha256":"dd22","size":70}]}
    ]
    """;

    [Fact]
    public void Go_Parse_FiltersStableWindowsSha256()
    {
        var list = GoFeed.Parse(GoSample);
        Assert.Equal(2, list.Count);
        Assert.Equal("1.23.4", list[0].Version);
        Assert.Equal("cc11", list[0].Sha256Hex);
        Assert.Equal("https://dl.google.com/go/go1.23.4.windows-amd64.zip", list[0].Url);
        Assert.False(list[0].Unverified);
    }

    [Fact]
    public void Go_Parse_CnMirrorRewritesBase()
    {
        var list = GoFeed.Parse(GoSample, cnMirror: true);
        Assert.StartsWith(GoFeed.CnBase, list[0].Url);
    }

    private const string GradleSample = """
    [
      {"version":"9.0.0-rc-1","rcFor":"9.0.0","downloadUrl":"https://services.gradle.org/distributions/gradle-9.0.0-rc-1-bin.zip"},
      {"version":"8.12","snapshot":false,"downloadUrl":"https://services.gradle.org/distributions/gradle-8.12-bin.zip","downloadSize":130000000},
      {"version":"8.11.1","downloadUrl":"https://services.gradle.org/distributions/gradle-8.11.1-bin.zip","downloadSize":129000000},
      {"version":"7.6.4","downloadUrl":"https://services.gradle.org/distributions/gradle-7.6.4-bin.zip"},
      {"version":"6.9.4","broken":true,"downloadUrl":"https://services.gradle.org/distributions/gradle-6.9.4-bin.zip"}
    ]
    """;

    [Fact]
    public void Gradle_Parse_SkipsRcBrokenKeepsBin()
    {
        var list = GradleFeed.Parse(GradleSample);
        Assert.Equal(3, list.Count);
        Assert.Equal("8.12", list[0].Version);
        Assert.Equal("gradle-8.12-bin.zip", list[0].FileName);
        Assert.Equal("https://services.gradle.org/distributions/gradle-8.12-bin.zip.sha256", list[0].ChecksumUrl);
        Assert.Null(list[0].ChecksumFileName);
    }

    [Fact]
    public void Gradle_Parse_CnMirrorRewritesBase()
    {
        var list = GradleFeed.Parse(GradleSample, cnMirror: true);
        Assert.Equal("https://mirrors.cloud.tencent.com/gradle/gradle-8.12-bin.zip", list[0].Url);
    }

    private const string NginxSample = """
    <html><body>
    <a href="/download/nginx-1.28.0.zip">nginx-1.28.0.zip</a>
    <a href="/download/nginx-1.28.0.zip.asc">pgp</a>
    <a href="/download/nginx-1.27.4.zip">nginx-1.27.4.zip</a>
    <a href="/download/nginx-1.26.2.zip">nginx-1.26.2.zip</a>
    <a href="/download/nginx-1.26.2.zip">dup</a>
    </body></html>
    """;

    [Fact]
    public void Nginx_Parse_DedupSortUnverified()
    {
        var list = NginxFeed.Parse(NginxSample);
        Assert.Equal(3, list.Count);
        Assert.Equal("1.28.0", list[0].Version);
        Assert.Equal("https://nginx.org/download/nginx-1.26.2.zip", list[2].Url);
        Assert.True(list[0].Unverified);
    }

    private const string PythonSample = """
    <html><body>
    <a href="3.13.1/">3.13.1/</a>
    <a href="3.13.0rc2/">rc dir</a>
    <a href="3.12.7/">3.12.7/</a>
    <a href="3.8.10/">3.8.10/</a>
    <a href="3.7.9/">old</a>
    <a href="2.7.18/">py2</a>
    </body></html>
    """;

    [Fact]
    public void Python_Parse_FinalVersionsSilentRoot()
    {
        var list = PythonFeed.Parse(PythonSample, cnMirror: false, @"C:\Tools\python");
        Assert.Equal(3, list.Count); // 3.7/2.7 剔除
        Assert.Equal("3.13.1", list[0].Version);
        Assert.Equal("python-3.13.1-amd64.exe", list[0].FileName);
        Assert.Equal(@"C:\Tools\python\3.13.1", list[0].SilentInstallRoot);
        Assert.True(list[0].Unverified);
    }

    [Fact]
    public void Python_Parse_CnMirrorRewritesBase()
    {
        var list = PythonFeed.Parse(PythonSample, cnMirror: true, @"C:\Tools\python");
        Assert.StartsWith(PythonFeed.CnBase, list[0].Url);
        Assert.Contains("/3.13.1/python-3.13.1-amd64.exe", list[0].Url);
    }

    [Fact]
    public void BareSha256_Parse()
    {
        Assert.Null(ToolInstaller.ParseBareSha256("a1b2"));
        var hex64 = new string('a', 64);
        Assert.Equal(hex64, ToolInstaller.ParseBareSha256($"  {hex64}  \n"));
        Assert.Null(ToolInstaller.ParseBareSha256("not a hash"));
    }
}
