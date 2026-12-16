using EnvManager.Core.Environment;
using Xunit;

namespace EnvManager.Core.Tests;

/// <summary>5.3 敏感关键词清单 + 13 章错误码语义。</summary>
public class GapSecurityTests
{
    [Theory]
    [InlineData("DB_PASSWORD", true)]
    [InlineData("API_KEY", true)]
    [InlineData("ACCESS_TOKEN", true)]
    [InlineData("MY_CONN_CONNECTION_STRING", true)]
    [InlineData("SESSION_COOKIE", true)]
    [InlineData("AWS_SECRET", true)]
    [InlineData("JAVA_HOME", false)]
    [InlineData("Path", false)]
    [InlineData("WORKSPACE_ROOT", false)]
    public void SensitiveNames_MatchDesignDocList(string name, bool sensitive) =>
        Assert.Equal(sensitive, EnvVarSecurity.IsSensitiveName(name));
}
