using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.RuntimeStacks;
using Xunit;

namespace EnvManager.Core.Tests.RuntimeStacks;

/// <summary>24.4:release metadata 解析、兜底生命周期、检测×目录合并。</summary>
public class DotNetCatalogTests
{
    private const string ReleasesJson = """
    {
      "channel": "10.0",
      "latest-release": "10.0.2",
      "releases": [
        {
          "release_date": "2025-11-11",
          "version": "10.0.2",
          "lifecycle": { "support-phase": "lts", "eol-date": "2028-11-14" },
          "desktop": {
            "version": "10.0.2",
            "files": [
              { "name": "windowsdesktop-runtime-10.0.2-win-x64.exe",
                "url": "https://d/desktop-runtime-10.0.2-win-x64.exe",
                "hash": "sXvEhDesktopX64HashBase64AAAAAAAAAAAAAAAAAAAAAA=",
                "type": "exe", "size": 65000000 },
              { "name": "windowsdesktop-runtime-10.0.2-win-x86.exe",
                "url": "https://d/desktop-runtime-10.0.2-win-x86.exe",
                "hash": "sXvEhDesktopX86HashBase64AAAAAAAAAAAAAAAAAAAAAA=",
                "type": "exe" },
              { "name": "windowsdesktop-runtime-10.0.2-linux-x64.tar.gz",
                "url": "https://d/desktop-linux-x64.tar.gz",
                "hash": "AAA=", "type": "tar.gz" }
            ]
          },
          "aspnetcore-runtime": {
            "version": "10.0.2",
            "files": [
              { "name": "aspnetcore-runtime-10.0.2-win-x64.exe",
                "url": "https://d/aspnet-runtime-10.0.2-win-x64.exe",
                "hash": "sXvEhAspNetX64HashBase64AAAAAAAAAAAAAAAAAAAAAAA=",
                "type": "exe" }
            ]
          },
          "runtime": {
            "version": "10.0.2",
            "files": [
              { "name": "dotnet-runtime-10.0.2-win-x64.exe",
                "url": "https://d/dotnet-runtime-10.0.2-win-x64.exe",
                "hash": "sXvEhRuntimeX64HashBase64AAAAAAAAAAAAAAAAAAAAAA=",
                "type": "exe" }
            ]
          },
          "sdk": {
            "version": "10.0.102",
            "files": [
              { "name": "dotnet-sdk-10.0.102-win-x64.exe",
                "url": "https://d/dotnet-sdk-10.0.102-win-x64.exe",
                "hash": "sXvEhSdkX64HashBase64AAAAAAAAAAAAAAAAAAAAAAAAA=",
                "type": "exe" }
            ]
          }
        }
      ]
    }
    """;

    [Fact]
    public void Parse_ExtractsPackagesAndLifecycle()
    {
        var r = DotNetCatalog.Parse("10.0", ReleasesJson);
        Assert.NotNull(r);
        Assert.Equal("10.0", r!.Channel);
        Assert.Equal("10.0.2", r.LatestVersion);
        Assert.Equal(RuntimeSupportPhase.Supported, r.Phase);
        Assert.Equal("2028-11-14", r.EolDate);

        Assert.NotNull(r.DesktopX64);
        Assert.Equal("dotnet-desktop-10.0-x64", r.DesktopX64!.ProductId);
        Assert.Equal("windowsdesktop-runtime-10.0.2-win-x64.exe", r.DesktopX64.FileName);
        Assert.Equal("sXvEhDesktopX64HashBase64AAAAAAAAAAAAAAAAAAAAAA=", r.DesktopX64.ExpectedHashBase64);
        Assert.Equal("sha512", r.DesktopX64.HashAlgo);
        Assert.Contains("{log}", r.DesktopX64.Arguments);
        Assert.Equal(65000000, r.DesktopX64.SizeBytes);

        Assert.NotNull(r.DesktopX86);
        Assert.Equal("dotnet-desktop-10.0-x86", r.DesktopX86!.ProductId);
        Assert.NotNull(r.AspNetX64);
        Assert.Equal("aspnetcore-10.0-x64", r.AspNetX64!.ProductId);
        Assert.NotNull(r.RuntimeX64);
        Assert.Equal("dotnet-runtime-10.0-x64", r.RuntimeX64!.ProductId);
        Assert.NotNull(r.SdkX64);
        Assert.Equal("sdk-10.0-x64", r.SdkX64!.ProductId);
    }

    [Fact]
    public void Parse_UnderscoreKeyAndEolPhase()
    {
        var json = """
        {
          "releases": [
            {
              "version": "6.0.36",
              "lifecycle": { "support-phase": "eol", "eol-date": "2024-11-12" },
              "desktop": {
                "files": [
                  { "name": "windowsdesktop-runtime-6.0.36-win-x64.exe",
                    "url": "https://d/a.exe", "hash": "AAA=", "type": "exe" }
                ]
              },
              "aspnetcore_runtime": {
                "files": [
                  { "name": "aspnetcore-runtime-6.0.36-win-x64.exe",
                    "url": "https://d/b.exe", "hash": "BBB=", "type": "exe" }
                ]
              }
            }
          ]
        }
        """;
        var r = DotNetCatalog.Parse("6.0", json);
        Assert.NotNull(r);
        Assert.Equal(RuntimeSupportPhase.Eol, r!.Phase);
        Assert.Equal("2024-11-12", r.EolDate);
        Assert.NotNull(r.DesktopX64);
        Assert.NotNull(r.AspNetX64); // 下划线键名兼容
        Assert.Null(r.SdkX64);
        Assert.Null(r.RuntimeX64);
    }

    [Fact]
    public void Parse_MissingLifecycle_UsesFallback()
    {
        var json = """
        { "releases": [ { "version": "9.0.0", "desktop": { "files": [] } } ] }
        """;
        var r = DotNetCatalog.Parse("9.0", json);
        Assert.NotNull(r);
        Assert.Equal(RuntimeSupportPhase.Eol, r!.Phase);
        Assert.Equal("2026-11-10", r.EolDate);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "releases": [] }""")]
    public void Parse_CorruptOrEmpty_ReturnsNull(string json) =>
        Assert.Null(DotNetCatalog.Parse("10.0", json));

    [Fact]
    public void MetadataUrl_Format()
    {
        Assert.Equal(
            "https://builds.dotnet.microsoft.com/dotnet/release-metadata/8.0/releases.json",
            DotNetCatalog.MetadataUrl("8.0"));
        Assert.Equal(
            "https://dotnetcli.azureedge.net/dotnet/release-metadata/8.0/releases.json",
            DotNetCatalog.MetadataUrlFallback("8.0"));
    }

    [Fact]
    public void FallbackLifecycle_ContainsAllChannels()
    {
        foreach (var channel in DotNetCatalog.Channels)
        {
            Assert.True(DotNetCatalog.FallbackLifecycle.ContainsKey(channel));
        }

        Assert.Equal(RuntimeSupportPhase.Supported, DotNetCatalog.FallbackLifecycle["10.0"].Phase);
        Assert.Equal("2028-11-14", DotNetCatalog.FallbackLifecycle["10.0"].EolDate);
        Assert.Equal(RuntimeSupportPhase.Eol, DotNetCatalog.FallbackLifecycle["5.0"].Phase);
    }

    private static RuntimeProduct Detected(
        string id, RuntimeKind kind, RuntimeArch arch, string version) => new()
    {
        Id = id,
        DisplayName = $"{kind} {version}",
        Version = version,
        Kind = kind,
        Architecture = arch,
        Status = RuntimeDetectionStatus.Installed,
        InstalledVersion = version,
    };

    [Fact]
    public void BuildDotNetRows_InstalledLatest_NoPackage()
    {
        var catalog = DotNetCatalog.Parse("10.0", ReleasesJson);
        var detected = new[] { Detected("dotnet-desktop-10.0-x64", RuntimeKind.DotNetDesktop, RuntimeArch.X64, "10.0.2") };
        var rows = DotNetCatalog.BuildDotNetRows(detected, new Dictionary<string, DotNetChannelRelease?> { ["10.0"] = catalog });
        var row = rows.Single(r => r.Product.Id == "dotnet-desktop-10.0-x64");
        Assert.Equal(RuntimeDetectionStatus.Installed, row.Product.Status);
        Assert.Null(row.Package);
    }

    [Fact]
    public void BuildDotNetRows_Outdated_UpdateAvailableWithPackage()
    {
        var catalog = DotNetCatalog.Parse("10.0", ReleasesJson);
        var detected = new[] { Detected("dotnet-desktop-10.0-x64", RuntimeKind.DotNetDesktop, RuntimeArch.X64, "10.0.1") };
        var rows = DotNetCatalog.BuildDotNetRows(detected, new Dictionary<string, DotNetChannelRelease?> { ["10.0"] = catalog });
        var row = rows.Single(r => r.Product.Id == "dotnet-desktop-10.0-x64");
        Assert.Equal(RuntimeDetectionStatus.UpdateAvailable, row.Product.Status);
        Assert.Equal(RuntimeSupportPhase.Supported, row.Product.SupportPhase);
        Assert.NotNull(row.Package);
        Assert.Equal("dotnet-desktop-10.0-x64", row.Package!.ProductId);
    }

    [Fact]
    public void BuildDotNetRows_NotInstalled_WithPackage()
    {
        var catalog = DotNetCatalog.Parse("10.0", ReleasesJson);
        var rows = DotNetCatalog.BuildDotNetRows([], new Dictionary<string, DotNetChannelRelease?> { ["10.0"] = catalog });
        var row = rows.Single(r => r.Product.Id == "dotnet-desktop-10.0-x64");
        Assert.Equal(RuntimeDetectionStatus.NotInstalled, row.Product.Status);
        Assert.Equal("10.0.2", row.Product.Version);
        Assert.NotNull(row.Package);
    }

    [Fact]
    public void BuildDotNetRows_EolNotInstalled_EndOfSupportNoPackage()
    {
        var eol = new DotNetChannelRelease(
            "8.0", "8.0.20", RuntimeSupportPhase.Eol, "2026-11-10",
            new RuntimePackage
            {
                ProductId = "dotnet-desktop-8.0-x64", DisplayName = "d", Arch = RuntimeArch.X64,
                Kind = RuntimeKind.DotNetDesktop, Url = "https://d", FileName = "d.exe",
            },
            null, null, null, null);
        var rows = DotNetCatalog.BuildDotNetRows([], new Dictionary<string, DotNetChannelRelease?> { ["8.0"] = eol });
        var row = rows.Single(r => r.Product.Id == "dotnet-desktop-8.0-x64");
        Assert.Equal(RuntimeDetectionStatus.EndOfSupport, row.Product.Status);
        Assert.Equal(RuntimeSupportPhase.Eol, row.Product.SupportPhase);
        Assert.Null(row.Package);
    }

    [Fact]
    public void BuildDotNetRows_EolInstalled_StaysInstalledWithEolPhase()
    {
        var eol = new DotNetChannelRelease(
            "8.0", "8.0.20", RuntimeSupportPhase.Eol, "2026-11-10",
            null, null, null, null, null);
        var detected = new[] { Detected("dotnet-desktop-8.0-x64", RuntimeKind.DotNetDesktop, RuntimeArch.X64, "8.0.10") };
        var rows = DotNetCatalog.BuildDotNetRows(detected, new Dictionary<string, DotNetChannelRelease?> { ["8.0"] = eol });
        var row = rows.Single(r => r.Product.Id == "dotnet-desktop-8.0-x64");
        Assert.Equal(RuntimeDetectionStatus.Installed, row.Product.Status);
        Assert.Equal(RuntimeSupportPhase.Eol, row.Product.SupportPhase);
        Assert.Null(row.Package);
    }

    [Fact]
    public void BuildDotNetRows_ExtraDetectedRow_Preserved()
    {
        var detected = new[] { Detected("sdk-10.0-x86", RuntimeKind.DotNetSdk, RuntimeArch.X86, "10.0.100") };
        var rows = DotNetCatalog.BuildDotNetRows(detected, new Dictionary<string, DotNetChannelRelease?>());
        var row = Assert.Single(rows);
        Assert.Equal("sdk-10.0-x86", row.Product.Id);
        Assert.Null(row.Package);
    }
}
