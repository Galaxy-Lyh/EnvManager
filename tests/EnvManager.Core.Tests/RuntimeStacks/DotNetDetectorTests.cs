using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.RuntimeStacks;
using Xunit;

namespace EnvManager.Core.Tests.RuntimeStacks;

/// <summary>24.2:.NET 本地检测(目录为准,list-runtimes 为辅助证据)。</summary>
public class DotNetDetectorTests
{
    private const string Root64 = @"C:\Program Files\dotnet";
    private const string Root32 = @"C:\Program Files (x86)\dotnet";

    private static RuntimeDetectionContext Ctx(FakeFs fs, FakeRunner runner) => new()
    {
        Fs = fs,
        Runner = runner,
        DotnetRootX64 = Root64,
        DotnetRootX86 = Root32,
        System32 = @"C:\Windows\System32",
        SysWow64 = @"C:\Windows\SysWOW64",
    };

    [Fact]
    public void Detect_Directories_HighestPatchPerLine()
    {
        var fs = new FakeFs(
            [Root64 + @"\dotnet.exe"],
            [
                Root64 + @"\shared\Microsoft.WindowsDesktop.App\10.0.1",
                Root64 + @"\shared\Microsoft.WindowsDesktop.App\10.0.2",
                Root64 + @"\shared\Microsoft.NETCore.App\10.0.2",
                Root64 + @"\shared\Microsoft.NETCore.App\8.0.11",
                Root64 + @"\shared\Microsoft.AspNetCore.App\9.0.5",
                Root64 + @"\sdk\10.0.100",
                Root64 + @"\sdk\10.0.102",
                Root32 + @"\shared\Microsoft.NETCore.App\8.0.11",
            ]);
        var rows = DotNetDetector.Detect(Ctx(fs, new FakeRunner()));

        var desktop = rows.Single(r => r.Id == "dotnet-desktop-10.0-x64");
        Assert.Equal("10.0.2", desktop.Version);
        Assert.Equal(RuntimeKind.DotNetDesktop, desktop.Kind);
        Assert.Equal(RuntimeDetectionStatus.Installed, desktop.Status);
        Assert.Equal(Root64 + @"\shared\Microsoft.WindowsDesktop.App", desktop.InstallLocation);
        Assert.Equal("Microsoft.WindowsDesktop.App 10.0.2", desktop.DisplayName);

        Assert.Contains(rows, r => r.Id == "dotnet-runtime-8.0-x64");
        var aspnet = rows.Single(r => r.Id == "aspnetcore-9.0-x64");
        Assert.Equal(RuntimeKind.AspNetCore, aspnet.Kind);
        var sdk = rows.Single(r => r.Id == "sdk-10.0-x64");
        Assert.Equal("10.0.102", sdk.Version);
        Assert.Equal(RuntimeKind.DotNetSdk, sdk.Kind);
        var x86 = rows.Single(r => r.Id == "dotnet-runtime-8.0-x86");
        Assert.Equal(RuntimeArch.X86, x86.Architecture);
    }

    [Fact]
    public void Detect_ListRuntimesEvidence_Appended()
    {
        var fs = new FakeFs(
            [Root64 + @"\dotnet.exe"],
            [
                Root64 + @"\shared\Microsoft.WindowsDesktop.App\10.0.2",
                Root64 + @"\sdk\10.0.102",
            ]);
        var runner = new FakeRunner()
            .Register(Root64 + @"\dotnet.exe", "--list-runtimes", FakeResults.Ok(
                "Microsoft.NETCore.App 10.0.2 [C:\\Program Files\\dotnet\\shared\\Microsoft.NETCore.App]\r\n" +
                "Microsoft.WindowsDesktop.App 10.0.2 [C:\\Program Files\\dotnet\\shared\\Microsoft.WindowsDesktop.App]\r\n"))
            .Register(Root64 + @"\dotnet.exe", "--list-sdks", FakeResults.Ok(
                "10.0.102 [C:\\Program Files\\dotnet\\sdk]\r\n"));

        var rows = DotNetDetector.Detect(Ctx(fs, runner));
        var desktop = rows.Single(r => r.Id == "dotnet-desktop-10.0-x64");
        Assert.Contains(desktop.Evidence, e => e.Contains("Microsoft.WindowsDesktop.App 10.0.2"));
        var sdk = rows.Single(r => r.Id == "sdk-10.0-x64");
        Assert.Contains(sdk.Evidence, e => e.Contains("10.0.102"));
    }

    [Fact]
    public void Detect_NoDotnetExe_DirectoryEvidenceOnly()
    {
        var fs = new FakeFs([], [Root64 + @"\shared\Microsoft.NETCore.App\10.0.2"]);
        var rows = DotNetDetector.Detect(Ctx(fs, new FakeRunner()));
        var only = Assert.Single(rows);
        Assert.Equal("dotnet-runtime-10.0-x64", only.Id);
        Assert.DoesNotContain(only.Evidence, e => e.Contains("dotnet --list"));
    }

    [Fact]
    public void Detect_CommandFails_NoError()
    {
        var fs = new FakeFs([Root64 + @"\dotnet.exe"], [Root64 + @"\shared\Microsoft.NETCore.App\10.0.2"]);
        var runner = new FakeRunner(); // 一切调用返回失败
        var rows = DotNetDetector.Detect(Ctx(fs, runner));
        Assert.Equal(RuntimeDetectionStatus.Installed, Assert.Single(rows).Status);
    }

    [Fact]
    public void ParseListRuntimes_ParsesBothFormats()
    {
        var output =
            "Microsoft.NETCore.App 8.0.11 [C:\\Program Files\\dotnet\\shared\\Microsoft.NETCore.App]\n" +
            "Microsoft.WindowsDesktop.App 10.0.1 [C:\\Program Files\\dotnet\\shared\\Microsoft.WindowsDesktop.App]\n" +
            "10.0.100 [C:\\Program Files\\dotnet\\sdk]\n" +
            "garbage line\n";
        var list = DotNetDetector.ParseListRuntimes(output);
        Assert.Equal(3, list.Count);
        Assert.Equal(("Microsoft.NETCore.App", "8.0.11", @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App"), list[0]);
        Assert.Equal(("Microsoft.WindowsDesktop.App", "10.0.1", @"C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App"), list[1]);
        Assert.Equal(("SDK", "10.0.100", @"C:\Program Files\dotnet\sdk"), list[2]);
    }
}
