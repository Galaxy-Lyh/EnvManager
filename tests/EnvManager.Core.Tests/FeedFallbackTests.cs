using EnvManager.Core.Install;

namespace EnvManager.Core.Tests;

/// <summary>api.github.com 不可达时的回退源解析(Git atom / FFmpeg latest 固定资产)。</summary>
public class FeedFallbackTests
{
    private const string AtomSample = """
    <?xml version="1.0" encoding="UTF-8"?>
    <feed xmlns="http://www.w3.org/2005/Atom" xml:lang="en-US">
      <entry>
        <link rel="alternate" type="text/html" href="https://github.com/git-for-windows/git/releases/tag/v2.98.0-rc2.windows.1"/>
        <title>rc preview</title>
      </entry>
      <entry>
        <link rel="alternate" type="text/html" href="https://github.com/git-for-windows/git/releases/tag/v2.56.1.windows.2"/>
        <title>latest stable</title>
      </entry>
      <entry>
        <link rel="alternate" type="text/html" href="https://github.com/git-for-windows/git/releases/tag/v2.47.1%282%29"/>
        <title>paren tag</title>
      </entry>
      <entry>
        <link rel="alternate" type="text/html" href="https://github.com/git-for-windows/git/releases/tag/v2.39.2"/>
        <title>old maintenance</title>
      </entry>
    </feed>
    """;

    [Fact]
    public void GitFeed_ParseAtom_DerivesAssetNamesAndSkipsRc()
    {
        var list = GitFeed.ParseAtom(AtomSample, @"C:\Program Files\Git");

        Assert.Equal(3, list.Count);
        Assert.Equal("2.56.1.2", list[0].Version);
        Assert.Equal("Git-2.56.1.2-64-bit.exe", list[0].FileName);
        Assert.Equal(
            "https://github.com/git-for-windows/git/releases/download/v2.56.1.windows.2/Git-2.56.1.2-64-bit.exe",
            list[0].Url);

        // v2.47.1(2):资产名保留 (2),URL 编码为 %28%29
        var paren = list.Single(r => r.Version == "2.47.1");
        Assert.Equal("Git-2.47.1(2)-64-bit.exe", paren.FileName);
        Assert.Contains("v2.47.1%282%29/Git-2.47.1%282%29-64-bit.exe", paren.Url);

        Assert.All(list, r =>
        {
            Assert.True(r.Unverified);
            Assert.Equal(@"C:\Program Files\Git", r.SilentInstallRoot);
        });
    }

    [Fact]
    public void GitFeed_ParseAtom_BadXmlReturnsEmpty()
    {
        Assert.Empty(GitFeed.ParseAtom("not xml at all <<", @"C:\Git"));
    }

    [Fact]
    public void GitFeed_ParseNpmmirror_DerivesDirectUrlsAndSkipsNonStable()
    {
        const string json = """
        [
          {"name":"untagged-8231769e9b878a01c378/","url":"u1"},
          {"name":"v2.11.1.mingit-prerelease.4/","url":"u2"},
          {"name":"v2.56.1.windows.2/","url":"u3"},
          {"name":"v2.47.1(2)/","url":"u4"},
          {"name":"v2.98.0-rc2.windows.1/","url":"u5"},
          {"name":"v2.39.2/","url":"u6"}
        ]
        """;
        var list = GitFeed.ParseNpmmirror(json, @"C:\Program Files\Git");

        Assert.Equal(3, list.Count);
        Assert.Equal("2.56.1.2", list[0].Version);
        Assert.Equal(
            "https://registry.npmmirror.com/-/binary/git-for-windows/v2.56.1.windows.2/Git-2.56.1.2-64-bit.exe",
            list[0].Url);
        var paren = list.Single(r => r.Version == "2.47.1");
        Assert.Contains("v2.47.1(2)/Git-2.47.1%282%29-64-bit.exe", paren.Url);
        Assert.All(list, r => Assert.True(r.Unverified));
    }

    [Fact]
    public void FfmpegFeed_LatestFallback_HasStableAssetUrl()
    {
        var r = FfmpegFeed.BuildLatestFallback();
        Assert.Equal("ffmpeg", r.ToolKey);
        Assert.Equal("master-latest", r.Version);
        Assert.Equal(
            "https://github.com/BtbN/FFmpeg-Builds/releases/latest/download/ffmpeg-master-latest-win64-gpl.zip",
            r.Url);
        Assert.True(r.Unverified);
    }
}
