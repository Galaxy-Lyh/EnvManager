using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.RuntimeStacks;
using Xunit;

namespace EnvManager.Core.Tests.RuntimeStacks;

/// <summary>24.3:VC++ 检测——注册表条目主判、DLL 文件版本辅助、x64/x86 独立、旧版单列。</summary>
public class VCppDetectorTests
{
    private const string Sys32 = @"C:\Windows\System32";
    private const string SysW = @"C:\Windows\SysWOW64";

    private static RuntimeDetectionContext Ctx(
        IReadOnlyList<VCppUninstallEntry> entries,
        FakeFs? fs = null,
        Func<string, string?>? fileVersion = null) => new()
    {
        Fs = fs ?? new FakeFs([], []),
        Runner = new FakeRunner(),
        DotnetRootX64 = @"C:\Program Files\dotnet",
        System32 = Sys32,
        SysWow64 = SysW,
        VcUninstallProbe = () => entries,
        FileVersionProbe = fileVersion,
    };

    [Fact]
    public void Detect_X64Installed_X86Missing()
    {
        var entries = new[]
        {
            new VCppUninstallEntry(
                "Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.40.33710",
                "14.40.33710", RuntimeArch.X64, "{guid}"),
        };
        var rows = VCppDetector.Detect(Ctx(entries));

        var x64 = rows.Single(r => r.Id == "vc2015-2022-x64");
        Assert.Equal(RuntimeDetectionStatus.Installed, x64.Status);
        Assert.Equal("14.40.33710", x64.Version);
        Assert.Contains(x64.Evidence, e => e.StartsWith("注册表: "));

        var x86 = rows.Single(r => r.Id == "vc2015-2022-x86");
        Assert.Equal(RuntimeDetectionStatus.NotInstalled, x86.Status);
        Assert.Equal("-", x86.Version);
    }

    [Fact]
    public void Detect_RegistryMissing_FallsBackToDllVersion()
    {
        var fs = new FakeFs([SysW + @"\vcruntime140.dll"], []);
        var rows = VCppDetector.Detect(Ctx(
            [], fs,
            path => path.EndsWith("vcruntime140.dll", StringComparison.OrdinalIgnoreCase) ? "14.40.33710.0" : null));
        var x86 = rows.Single(r => r.Id == "vc2015-2022-x86");
        Assert.Equal(RuntimeDetectionStatus.Installed, x86.Status);
        Assert.Equal("14.40.33710.0", x86.Version);
        Assert.Contains(x86.Evidence, e => e.Contains("vcruntime140.dll"));
    }

    [Fact]
    public void Detect_LegacyEntries_ListedSeparately()
    {
        var entries = new[]
        {
            new VCppUninstallEntry("Microsoft Visual C++ 2010  x64 Redistributable - v10.0.40219", "10.0.40219", RuntimeArch.X64, null),
            new VCppUninstallEntry("Microsoft Visual C++ 2013 Redistributable (x86) - 12.0.30501", "12.0.30501", RuntimeArch.X86, null),
        };
        var rows = VCppDetector.Detect(Ctx(entries));

        var vc2010 = rows.Single(r => r.Id == "vc2010-x64");
        Assert.Equal(RuntimeKind.VCppLegacy, vc2010.Kind);
        Assert.Equal(RuntimeDetectionStatus.Installed, vc2010.Status);
        var vc2013 = rows.Single(r => r.Id == "vc2013-x86");
        Assert.Equal(RuntimeKind.VCppLegacy, vc2013.Kind);
        Assert.Equal(2, rows.Count(r => r.Kind == RuntimeKind.VCppLegacy));
    }

    [Fact]
    public void ParseUninstall_HistoricNamesWithMajor14_AreCurrent()
    {
        var entries = new[]
        {
            new VCppUninstallEntry("Microsoft Visual C++ 2017 Redistributable (x64) - 14.16.27012", "14.16.27012", RuntimeArch.X64, null),
            new VCppUninstallEntry("Microsoft Visual C++ 2008 Redistributable - x86 9.0.30729.6161", "9.0.30729.6161", RuntimeArch.X86, null),
        };
        var (current, legacy) = VCppDetector.ParseUninstall(entries);
        Assert.Single(current);
        Assert.Equal("Microsoft Visual C++ 2017 Redistributable (x64) - 14.16.27012", current[0].DisplayName);
        Assert.Single(legacy);
    }

    [Fact]
    public void VCppPackages_FixedLinksNoHash()
    {
        var pkgs = VCppDetector.VCppPackages();
        Assert.Equal(10, pkgs.Count);
        // 本地文件名必须唯一,避免下载目录互相覆盖
        Assert.Equal(pkgs.Count, pkgs.Select(p => p.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var x64 = pkgs.Single(p => p.ProductId == "vc2015-2022-x64");
        Assert.Equal("https://aka.ms/vc14/vc_redist.x64.exe", x64.Url);
        Assert.Null(x64.ExpectedHashHex);
        Assert.Null(x64.ExpectedHashBase64);
        Assert.Contains("{log}", x64.Arguments);
        Assert.Contains("vc_redist.x86", pkgs.Single(p => p.ProductId == "vc2015-2022-x86").Url);
        var vc2005 = pkgs.Single(p => p.ProductId == "vc2005-x64");
        Assert.Contains("download.microsoft.com", vc2005.Url);
        Assert.Equal("vcredist2005_x64.exe", vc2005.FileName);
        Assert.Contains("/q", vc2005.Arguments);
        Assert.Contains("/quiet", pkgs.Single(p => p.ProductId == "vc2010-x64").Arguments);
    }
}
