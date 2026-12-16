using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.Environment;
using Xunit;

namespace EnvManager.Core.Tests;

public class CommandResolverTests
{
    private static readonly Dictionary<string, string?> Vars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JAVA_HOME"] = @"C:\nodejs",
        ["GONE"] = null,
    };

    private static string? Lookup(string name) => Vars.GetValueOrDefault(name);

    private static Func<string, bool> Exists(params string[] files) =>
        f => files.Contains(f, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void SystemFirst_WinnerAndShadowed()
    {
        var r = CommandResolver.Resolve("java",
            [@"C:\jdk\bin", @"%JAVA_HOME%\bin"],
            [@"C:\other"],
            Lookup,
            Exists(@"C:\jdk\bin\java.exe", @"C:\nodejs\bin\java.cmd", @"C:\other\java.exe"));
        Assert.Equal(3, r.Hits.Count);
        Assert.Equal(@"C:\jdk\bin\java.exe", r.Winner!.FilePath);
        Assert.Equal(EnvVarScope.System, r.Winner.Scope);
        Assert.Equal(2, r.Shadowed.Count);
        Assert.Equal(EnvVarScope.User, r.Shadowed[1].Scope);
    }

    [Fact]
    public void UnresolvedEntry_Skipped()
    {
        var r = CommandResolver.Resolve("java", [@"%GONE%\bin"], [], Lookup, _ => true);
        Assert.Empty(r.Hits);
        Assert.Null(r.Winner);
    }

    [Fact]
    public void SameDir_ExeWinsOverCmd()
    {
        var r = CommandResolver.Resolve("tool", [@"C:\bin"], [], Lookup,
            Exists(@"C:\bin\tool.cmd", @"C:\bin\tool.exe"));
        Assert.Single(r.Hits);
        Assert.EndsWith(".exe", r.Hits[0].FilePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CommandNameNormalized()
    {
        var r = CommandResolver.Resolve(@"C:\x\java.exe", [@"C:\x"], [], Lookup,
            Exists(@"C:\x\java.exe"));
        Assert.Single(r.Hits);
        Assert.Equal("java", r.Command);
    }

    [Fact]
    public void TrailingBackslash_Handled()
    {
        var r = CommandResolver.Resolve("node", [@"C:\node\"], [], Lookup,
            Exists(@"C:\node\node.exe"));
        Assert.Single(r.Hits);
        Assert.Equal(@"C:\node", r.Hits[0].Directory);
    }

    [Fact]
    public void NvmHome_WithExe_Detected()
    {
        var vars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["NVM_HOME"] = @"C:\nvm",
            ["NVM_SYMLINK"] = @"C:\nodejs",
        };
        var m = CommandResolver.DetectManagers(n => vars.GetValueOrDefault(n),
            f => f.Equals(@"C:\nvm\nvm.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Single(m);
        Assert.Equal("nvm-windows", m[0].Name);
        Assert.Contains("C:\\nodejs", m[0].Evidence);
    }

    [Fact]
    public void NvmHome_WithoutExe_NotDetected()
    {
        var vars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["NVM_HOME"] = @"C:\nvm",
        };
        var m = CommandResolver.DetectManagers(n => vars.GetValueOrDefault(n), _ => false);
        Assert.Empty(m);
    }
}
