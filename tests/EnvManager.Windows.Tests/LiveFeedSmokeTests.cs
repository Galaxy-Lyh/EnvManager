using System.Net.Http;
using System.Threading.Tasks;
using EnvManager.Core.Install;
using Xunit;

namespace EnvManager.Windows.Tests;

/// <summary>真实网络源冒烟:验证 Adoptium/Node/Maven 抓取→解析→校验文件全链路。离线环境会失败,可用 --filter "!Category=LiveNetwork" 排除。</summary>
[Trait("Category", "LiveNetwork")]
public class LiveFeedSmokeTests
{
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = System.TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) EnvManager/0.1");
        return c;
    }

    [Fact]
    public async Task Adoptium_Live_Parse()
    {
        var json = await Http.GetStringAsync(AdoptiumFeed.UrlFor(21));
        var releases = AdoptiumFeed.Parse("java", json);
        Assert.NotEmpty(releases);
        Assert.Contains(".zip", releases[0].Url);
        Assert.False(string.IsNullOrEmpty(releases[0].Version));
    }

    [Fact]
    public async Task Node_Live_Parse_And_Shasums()
    {
        var json = await Http.GetStringAsync(NodeFeed.OfficialBase + "index.json");
        var releases = NodeFeed.Parse(json);
        Assert.NotEmpty(releases);
        var r = releases.Find(x => x.Version.StartsWith("22.")) ?? releases[0];
        var shasums = await Http.GetStringAsync(r.ChecksumUrl!);
        Assert.False(string.IsNullOrEmpty(NodeFeed.ParseShasums(shasums, r.FileName)));
    }

    [Fact]
    public async Task Maven_Live_Parse_And_Sha512()
    {
        var xml = await Http.GetStringAsync(MavenFeed.MetadataUrl);
        var releases = MavenFeed.ParseMetadata(xml);
        Assert.NotEmpty(releases);
        var sha = await Http.GetStringAsync(releases[0].ChecksumUrl!);
        Assert.False(string.IsNullOrEmpty(MavenFeed.ParseSha512(sha)));
    }
}
