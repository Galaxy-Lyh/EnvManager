using System;
using System.Collections.Generic;
using EnvManager.Core.RuntimeStacks;
using Xunit;

namespace EnvManager.Core.Tests.RuntimeStacks;

/// <summary>24.6:退出码映射与成功判定。</summary>
public class RuntimeInstallServiceTests
{
    [Theory]
    [InlineData(null, "rtErrTimeout")]
    [InlineData(0, null)]
    [InlineData(3010, null)]
    [InlineData(1618, "rtErrInstallerBusy")]
    [InlineData(1638, "rtErrOtherVersion")]
    [InlineData(1602, "rtErrUserCancel")]
    [InlineData(1603, "rtErrFatal")]
    [InlineData(5, "rtErrCode5")]
    [InlineData(-2147024894, "rtErrCode-2147024894")]
    public void ExplainExitCode_Mapping(int? code, string? expected) =>
        Assert.Equal(expected, RuntimeInstallService.ExplainExitCode(code));

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, true)]
    [InlineData(3010, true)]
    [InlineData(1, false)]
    [InlineData(1603, false)]
    public void IsSuccess(int? code, bool expected) =>
        Assert.Equal(expected, RuntimeInstallService.IsSuccess(code));

    [Fact]
    public void InstallTimeout_AllowsLongRunningInstaller() =>
        Assert.Equal(1200000, RuntimeInstallService.InstallTimeoutMs);
}
