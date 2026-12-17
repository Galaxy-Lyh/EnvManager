using System.Linq;
using EnvManager.Core.Install;
using Xunit;

namespace EnvManager.Core.Tests;

public class DownloadSourcesTests
{
    [Fact]
    public void DotNetVisualStudioUrl_GainsBuildsAndHuaweiFallbacks()
    {
        var url = "https://download.visualstudio.microsoft.com/download/pr/abc/def/" +
            "windowsdesktop-runtime-8.0.29-win-x64.exe";
        var list = DownloadSources.Build(url);
        Assert.Equal(url, list[0]);
        Assert.Contains("builds.dotnet.microsoft.com/dotnet/WindowsDesktop/8.0.29/", list[1]);
        Assert.Contains("mirrors.huaweicloud.com/dotnet/WindowsDesktop/8.0.29/", list[2]);
    }

    [Theory]
    [InlineData("dotnet-runtime-9.0.5-win-x64.exe", "Runtime", "9.0.5")]
    [InlineData("aspnetcore-runtime-10.0.2-win-x86.exe", "ASPNetCore", "10.0.2")]
    [InlineData("dotnet-sdk-8.0.411-win-x64.exe", "SDK", "8.0.411")]
    public void DotNetFileNames_MapToCategories(string file, string category, string version)
    {
        var list = DownloadSources.Build($"https://download.visualstudio.microsoft.com/download/pr/x/{file}");
        Assert.Contains($"{category}/{version}/{file}", list[1]);
        Assert.Contains($"{category}/{version}/{file}", list[2]);
    }

    [Fact]
    public void NodeOfficialUrl_GainsCnMirrorAndBack()
    {
        var list = DownloadSources.Build(
            "https://nodejs.org/dist/v22.23.2/node-v22.23.2-win-x64.zip");
        Assert.Contains(list, u => u.StartsWith("https://cdn.npmmirror.com/binaries/node/v22.23.2/"));
        // 主源为镜像时,官方地址进入回退
        var back = DownloadSources.Build(
            "https://cdn.npmmirror.com/binaries/node/v22.23.2/node-v22.23.2-win-x64.zip");
        Assert.Contains(back, u => u.StartsWith("https://nodejs.org/dist/v22.23.2/"));
    }

    [Fact]
    public void MavenUrl_GainsCnAndArchiveFallbacks()
    {
        var list = DownloadSources.Build(
            "https://dlcdn.apache.org/maven/maven-3/3.8.6/binaries/apache-maven-3.8.6-bin.zip");
        Assert.Contains(list, u => u.StartsWith("https://mirrors.tuna.tsinghua.edu.cn/apache/maven/maven-3/3.8.6/"));
        Assert.Contains(list, u => u.StartsWith("https://archive.apache.org/dist/maven/maven-3/3.8.6/"));
    }

    [Fact]
    public void AdoptiumGithubUrl_GainsGhProxyFallback()
    {
        var gh = "https://github.com/adoptium/temurin8-binaries/releases/download/jdk8u492-b09/" +
            "OpenJDK8U-jdk_x64_windows_hotspot_8u492b09.zip";
        var list = DownloadSources.Build(gh);
        Assert.Contains(DownloadSources.GhProxyPrefix + gh, list);
        // 主源为代理时,官方 GitHub 地址进入回退
        var back = DownloadSources.Build(DownloadSources.GhProxyPrefix + gh);
        Assert.Equal(DownloadSources.GhProxyPrefix + gh, back[0]);
        Assert.Contains(gh, back);
    }

    [Fact]
    public void UnknownUrl_KeepsSingleCandidate()
    {
        var url = "https://example.com/tool.zip";
        Assert.Equal([url], DownloadSources.Build(url));
    }

    [Fact]
    public void NoDuplicatesAcrossCandidates()
    {
        var list = DownloadSources.Build($"{DownloadSources.DotNetHwBase}WindowsDesktop/8.0.29/windowsdesktop-runtime-8.0.29-win-x64.exe");
        Assert.Equal(list.Count, list.Distinct(System.StringComparer.OrdinalIgnoreCase).Count());
        Assert.StartsWith(DownloadSources.DotNetHwBase, list[0]);
    }
}
