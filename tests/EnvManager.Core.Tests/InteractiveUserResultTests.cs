using EnvManager.Core.Environment;

namespace EnvManager.Core.Tests;

public class InteractiveUserResultTests
{
    [Fact]
    public void RegistryRoot_WithSid_ReturnsHkeyUsersPath()
    {
        var result = new InteractiveUserResult
        {
            Success = true,
            Sid = "S-1-5-21-111-222-333-1001",
        };

        Assert.Equal(@"HKEY_USERS\S-1-5-21-111-222-333-1001", result.RegistryRoot);
    }

    [Fact]
    public void RegistryRoot_WithoutSid_ReturnsUnknown()
    {
        var result = InteractiveUserResult.Failed("无法解析 SID");

        Assert.Equal(@"HKEY_USERS\unknown", result.RegistryRoot);
        Assert.False(result.Success);
    }
}
