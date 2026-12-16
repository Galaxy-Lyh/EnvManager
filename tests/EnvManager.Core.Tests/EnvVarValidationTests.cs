using EnvManager.Core.Environment;
using Xunit;

namespace EnvManager.Core.Tests;

public class EnvVarValidationTests
{
    [Theory]
    [InlineData("JAVA_HOME", NameError.None)]
    [InlineData("Path", NameError.None)]
    [InlineData("My Var", NameError.None)]
    [InlineData("", NameError.Empty)]
    [InlineData("   ", NameError.Empty)]
    [InlineData(null, NameError.Empty)]
    [InlineData("A=B", NameError.InvalidChar)]
    [InlineData("A\tB", NameError.InvalidChar)]
    [InlineData("A\nB", NameError.InvalidChar)]
    public void CheckName_Basics(string? name, NameError expected)
    {
        Assert.Equal(expected, EnvVarValidation.CheckName(name));
    }

    [Fact]
    public void CheckName_TooLong()
    {
        Assert.Equal(NameError.TooLong, EnvVarValidation.CheckName(new string('X', 256)));
        Assert.Equal(NameError.None, EnvVarValidation.CheckName(new string('X', 255)));
    }

    [Theory]
    [InlineData("normal", false)]
    [InlineData("", false)]
    [InlineData("has\0nul", true)]
    public void IsValueInvalid_NulOnly(string value, bool expected)
    {
        Assert.Equal(expected, EnvVarValidation.IsValueInvalid(value));
    }
}
