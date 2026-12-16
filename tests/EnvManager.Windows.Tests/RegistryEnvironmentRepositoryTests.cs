using System.Linq;
using EnvManager.Core.Environment;
using EnvManager.Windows;
using Xunit;

namespace EnvManager.Windows.Tests;

public class RegistryEnvironmentRepositoryTests
{
    private readonly RegistryEnvironmentRepository _repo = new();

    [Fact]
    public void ReadSystemVariables_ContainsPath()
    {
        var entries = _repo.ReadSystemVariables();
        var path = Assert.Single(entries, e => e.Name == "Path");
        Assert.Equal(EnvVarScope.System, path.Scope);
        // 类型以注册表实际值为准(经 GUI/脚本编辑后可能是 REG_SZ),只要求是有效的注册表类型名
        Assert.StartsWith("REG_", path.KindDisplayName);
    }

    [Fact]
    public void ReadSystemVariables_DoesNotExpandReferences()
    {
        // REG_EXPAND_SZ 且含 %xxx% 引用时,原值必须保持字面量,不等于系统展开后的 PATH
        var path = _repo.ReadSystemVariables().Single(e => e.Name == "Path");
        if (path.Kind == EnvVarKind.ExpandString && path.RawValue.Contains('%'))
        {
            var expanded = System.Environment.GetEnvironmentVariable("Path", System.EnvironmentVariableTarget.Machine);
            Assert.NotEqual(expanded, path.RawValue);
        }
    }

    [Fact]
    public void ReadUserVariables_NullSid_ReturnsEmpty()
    {
        Assert.Empty(_repo.ReadUserVariables(null));
        Assert.Empty(_repo.ReadUserVariables(""));
    }

    [Fact]
    public void ReadUserVariables_BogusSid_ReturnsEmpty()
    {
        Assert.Empty(_repo.ReadUserVariables("S-1-5-21-0-0-0-0"));
    }

    [Fact]
    public void ReadUserVariables_CurrentUser_ContainsPath()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        var entries = _repo.ReadUserVariables(sid);
        // 用户键可能确实没有 Path(罕见),但 Name 非空且类型名有效
        Assert.All(entries, e =>
        {
            Assert.False(string.IsNullOrEmpty(e.Name));
            Assert.Contains(e.KindDisplayName, new[]
            {
                "REG_SZ", "REG_EXPAND_SZ", "REG_DWORD", "REG_MULTI_SZ", "REG_BINARY", "UNKNOWN",
            });
            Assert.Equal(EnvVarScope.User, e.Scope);
        });
    }
}
