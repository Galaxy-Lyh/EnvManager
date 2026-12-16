using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.RuntimeStacks;
using Xunit;

namespace EnvManager.Core.Tests.RuntimeStacks;

/// <summary>24.5:DirectX 旧版 DLL 探测与 dxdiag XML 解析。</summary>
public class DirectXDetectorTests
{
    private const string Sys32 = @"C:\Windows\System32";
    private const string SysW = @"C:\Windows\SysWOW64";

    [Fact]
    public void DetectLegacy_PresentAndMissing()
    {
        var fs = new FakeFs([Sys32 + @"\XInput1_3.dll"], []);
        var ctx = new RuntimeDetectionContext
        {
            Fs = fs,
            Runner = new FakeRunner(),
            DotnetRootX64 = @"C:\Program Files\dotnet",
            System32 = Sys32,
            SysWow64 = SysW,
            FileVersionProbe = path =>
                path.EndsWith("XInput1_3.dll", StringComparison.OrdinalIgnoreCase) ? "9.29.952.0" : null,
        };
        var rows = DirectXDetector.DetectLegacy(ctx);

        var xinput = rows.Single(r => r.Id == "dx-xinput1_3-x64");
        Assert.Equal(RuntimeDetectionStatus.Installed, xinput.Status);
        Assert.Equal("9.29.952.0", xinput.Version);
        Assert.Contains(xinput.Evidence, e => e.Contains("文件已发现"));
        Assert.Contains(xinput.Evidence, e => e.Contains("9.29.952.0"));

        var d3dx = rows.Single(r => r.Id == "dx-d3dx9_43-x86");
        Assert.Equal(RuntimeDetectionStatus.NotInstalled, d3dx.Status);
        Assert.Equal(2 * DirectXDetector.KnownLegacyDlls.Length, rows.Count);
    }

    [Fact]
    public void DetectLegacy_NoSysWow64_OnlyX64Rows()
    {
        var ctx = new RuntimeDetectionContext
        {
            Fs = new FakeFs([], []),
            Runner = new FakeRunner(),
            DotnetRootX64 = @"C:\Program Files\dotnet",
            System32 = Sys32,
            SysWow64 = null,
        };
        var rows = DirectXDetector.DetectLegacy(ctx);
        Assert.Equal(DirectXDetector.KnownLegacyDlls.Length, rows.Count);
        Assert.All(rows, r => Assert.Equal(RuntimeArch.X64, r.Architecture));
    }

    [Fact]
    public void DxdiagPackage_SelfExtractShape()
    {
        var pkg = DirectXDetector.DxdiagPackage();
        Assert.Equal("directx_redist.exe", pkg.FileName);
        Assert.Equal("DXSETUP.exe", pkg.ExtractThenRun);
        Assert.Equal(["/silent"], pkg.InnerArguments);
        Assert.Contains(pkg.Arguments, a => a.Contains("{dir}"));
        Assert.Equal(RuntimeKind.DirectXLegacy, pkg.Kind);
    }

    [Fact]
    public void DxdiagReport_Parse_Sample()
    {
        const string xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <DxDiag>
          <SystemInformation>
            <SystemItem Name="Operating System" Value="Windows 11 Pro (23H2), build 22631"/>
            <SystemItem Name="DxDiag Version" Value="10.0.22621.1"/>
            <SystemItem Name="DirectX Version" Value="DirectX 12"/>
            <SystemItem Name="Card Name" Value="NVIDIA GeForce RTX 3060"/>
            <SystemItem Name="Driver Version" Value="31.0.15.3143"/>
            <SystemItem Name="Driver Date" Value="11/21/2023"/>
            <SystemItem Name="WDDM Version" Value="3.0"/>
            <SystemItem Name="Card Name" Value="Intel UHD Graphics 770"/>
            <SystemItem Name="Driver Version" Value="31.0.101.2115"/>
          </SystemInformation>
        </DxDiag>
        """;
        var info = DxdiagReport.Parse(xml);
        Assert.NotNull(info);
        Assert.Equal("Windows 11 Pro (23H2), build 22631", info!.OsVersion);
        Assert.Equal("10.0.22621.1", info.DxDiagVersion);
        Assert.Equal("DirectX 12", info.DirectXVersion);
        Assert.Equal(2, info.Gpus.Count);
        Assert.Equal("NVIDIA GeForce RTX 3060", info.Gpus[0].Name);
        Assert.Equal("31.0.15.3143", info.Gpus[0].DriverVersion);
        Assert.Equal("11/21/2023", info.Gpus[0].DriverDate);
        Assert.Equal("3.0", info.Gpus[0].WddmVersion);
        Assert.Equal("Intel UHD Graphics 770", info.Gpus[1].Name);
        Assert.Null(info.Gpus[1].DriverDate);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml at all <<<")]
    [InlineData("<Root><Nothing/></Root>")]
    public void DxdiagReport_Corrupt_ReturnsNull(string content) =>
        Assert.Null(DxdiagReport.Parse(content));
}
