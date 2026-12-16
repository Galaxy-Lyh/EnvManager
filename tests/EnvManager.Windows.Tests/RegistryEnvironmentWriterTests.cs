using System.Linq;
using EnvManager.Core.Environment;
using EnvManager.Windows;
using Xunit;

namespace EnvManager.Windows.Tests;

/// <summary>写入器往返测试:写当前用户 Environment 键后立即清理(不依赖管理员)。</summary>
public class RegistryEnvironmentWriterTests
{
    private const string TestName = "EnvManagerWriteTest";

    [Fact]
    public void Set_Delete_Roundtrip_OnUserScope()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        var writer = new RegistryEnvironmentWriter();
        var reader = new RegistryEnvironmentRepository();

        try
        {
            writer.SetValue(EnvVarScope.User, sid, TestName, EnvVarKind.ExpandString, @"%SystemRoot%\test");
            var entry = reader.ReadUserVariables(sid).Single(e => e.Name == TestName);
            Assert.Equal(@"%SystemRoot%\test", entry.RawValue);
            Assert.Equal("REG_EXPAND_SZ", entry.KindDisplayName);

            writer.SetValue(EnvVarScope.User, sid, TestName, EnvVarKind.String, "changed");
            entry = reader.ReadUserVariables(sid).Single(e => e.Name == TestName);
            Assert.Equal("changed", entry.RawValue);
            Assert.Equal("REG_SZ", entry.KindDisplayName);
        }
        finally
        {
            writer.DeleteValue(EnvVarScope.User, sid, TestName);
        }

        Assert.DoesNotContain(reader.ReadUserVariables(sid), e => e.Name == TestName);
    }

    [Fact]
    public void SetValue_RejectsNonStringKind()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        var writer = new RegistryEnvironmentWriter();
        Assert.Throws<System.ArgumentException>(
            () => writer.SetValue(EnvVarScope.User, sid, TestName, EnvVarKind.DWord, "1"));
    }

    [Fact]
    public void DeleteValue_Missing_Throws()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        var writer = new RegistryEnvironmentWriter();
        Assert.Throws<System.InvalidOperationException>(
            () => writer.DeleteValue(EnvVarScope.User, sid, "EnvManagerNoSuchVar12345"));
    }

    [Fact]
    public void SetValue_NullSid_UserScope_Throws()
    {
        var writer = new RegistryEnvironmentWriter();
        Assert.Throws<System.InvalidOperationException>(
            () => writer.SetValue(EnvVarScope.User, null, TestName, EnvVarKind.String, "x"));
    }

    [Fact]
    public void Broadcast_DoesNotThrow()
    {
        new RegistryEnvironmentWriter().BroadcastEnvironmentChange();
    }
}
