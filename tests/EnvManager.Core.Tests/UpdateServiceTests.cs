using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EnvManager.Core.Update;
using Xunit;

namespace EnvManager.Core.Tests;

/// <summary>18.1-24/26:GitHub manifest 解析、版本比较、损坏 JSON。</summary>
public class UpdateServiceTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("v1.10.0", "1.9.0", 1)]           // 语义化而非字符串比较
    [InlineData("v2.0.0", "2.0.0", 0)]
    [InlineData("1.2.3", "1.2.3-rc1", 1)]          // 稳定 > 预发布
    [InlineData("1.2.3-rc1", "1.2.3-rc2", -1)]
    [InlineData("1.2", "1.2.0", 0)]
    [InlineData("", "0.0.1", -1)]
    public void Semver_ComparesNumerically(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(Semver.Compare(a, b)));

    [Fact]
    public void ParseReleases_ExcludesDrafts_PicksAssets()
    {
        var json = """
        [
          { "draft": true, "tag_name": "v9.9.9", "prerelease": false, "assets": [] },
          { "draft": false, "tag_name": "v1.1.0", "prerelease": false, "body": "notes",
            "published_at": "2026-12-16T10:00:00Z",
            "assets": [
              { "name": "EnvManager-1.1.0-Setup-x64.exe", "size": 100,
                "browser_download_url": "https://github.com/o/r/releases/download/v1.1.0/setup.exe" },
              { "name": "EnvManager-1.1.0-Portable-x64.exe", "size": 200,
                "browser_download_url": "https://github.com/o/r/releases/download/v1.1.0/portable.exe" },
              { "name": "SHA256SUMS.txt", "size": 3,
                "browser_download_url": "https://github.com/o/r/releases/download/v1.1.0/SHA256SUMS.txt" }
            ] }
        ]
        """;
        var list = UpdateService.ParseReleases(json);
        var only = Assert.Single(list);
        Assert.Equal("1.1.0", only.Version);
        Assert.NotNull(only.Installer);
        Assert.NotNull(only.Portable);
        Assert.NotNull(only.Sha256Sums);
    }

    [Fact]
    public void ParseReleases_SingleObject_Works()
    {
        var list = UpdateService.ParseReleases(
            """{ "tag_name": "v0.2.0", "prerelease": true, "assets": [] }""");
        Assert.True(Assert.Single(list).Prerelease);
    }

    [Fact]
    public void ParseReleases_CorruptJson_Throws() =>
        Assert.ThrowsAny<Exception>(() => UpdateService.ParseReleases("{ not json"));

    [Fact]
    public async Task CheckAsync_EmptyRepo_ReturnsErrorNotThrow()
    {
        var svc = new UpdateService(new HttpClient());
        var res = await svc.CheckAsync("", "stable", "0.1.0", CancellationToken.None);
        Assert.Equal("repo_empty", res.Error);
        Assert.False(res.IsNewer);
    }
}
