using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.Environment;
using Xunit;

namespace EnvManager.Core.Tests;

public class PathParserTests
{
    private static readonly Dictionary<string, string?> Vars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JAVA_HOME"] = @"C:\Program Files\Java\jdk-17",
        ["SystemRoot"] = @"C:\Windows",
        ["A"] = "%B%",
        ["B"] = "%A%",
    };

    [Fact]
    public void Split_KeepsConsecutiveAndEdgeEmptyEntries()
    {
        var entries = PathParser.Split(";C:\\a;;C:\\b;");
        Assert.Equal(["", "C:\\a", "", "C:\\b", ""], entries);
    }

    [Fact]
    public void Split_Join_Roundtrip_IsLossless()
    {
        const string raw = @"%JAVA_HOME%\bin;;C:\Windows\system32; ;C:\tool\";
        Assert.Equal(raw, PathParser.Join(PathParser.Split(raw)));
    }

    [Fact]
    public void Split_NullOrEmpty_ReturnsEmptyList()
    {
        Assert.Empty(PathParser.Split(null));
        Assert.Empty(PathParser.Split(""));
    }

    [Fact]
    public void Expand_ResolvesVariableReference()
    {
        var r = PathParser.Expand(@"%JAVA_HOME%\bin", name => Vars.GetValueOrDefault(name));
        Assert.Equal(@"C:\Program Files\Java\jdk-17\bin", r.Value);
        Assert.True(r.FullyExpanded);
        Assert.False(r.HasCycle);
    }

    [Fact]
    public void Expand_Unresolved_KeepsLiteralAndReports()
    {
        var r = PathParser.Expand(@"%NO_SUCH%\x", name => Vars.GetValueOrDefault(name));
        Assert.Equal(@"%NO_SUCH%\x", r.Value);
        Assert.False(r.FullyExpanded);
        Assert.Equal(["NO_SUCH"], r.Unresolved);
    }

    [Fact]
    public void Expand_ChainedReferences()
    {
        var vars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["X"] = @"%JAVA_HOME%\x",
        };
        var r = PathParser.Expand(@"%X%", name => vars.GetValueOrDefault(name) ?? Vars.GetValueOrDefault(name));
        Assert.Equal(@"C:\Program Files\Java\jdk-17\x", r.Value);
    }

    [Fact]
    public void Expand_Cycle_IsDetectedNotHang()
    {
        var r = PathParser.Expand("%A%", name => Vars.GetValueOrDefault(name));
        Assert.True(r.HasCycle);
        Assert.False(r.FullyExpanded);
    }

    [Fact]
    public void Expand_NoTokens_PassesThrough()
    {
        var r = PathParser.Expand(@"C:\plain\dir", _ => null);
        Assert.Equal(@"C:\plain\dir", r.Value);
        Assert.True(r.FullyExpanded);
    }

    [Theory]
    [InlineData(@"C:\a\", @"C:\a")]
    [InlineData("  C:\\b  ", @"C:\b")]
    [InlineData(@"""C:\c""", @"C:\c")]
    [InlineData(@"C:\d", @"C:\d")]
    public void NormalizeForCompare_TrimsSlashesQuotesSpaces(string input, string expected)
    {
        Assert.Equal(expected.ToUpperInvariant(), PathParser.NormalizeForCompare(input));
    }

    [Theory]
    [InlineData(@"C:\Windows", true)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"tools\bin", false)]
    [InlineData(@".\local", false)]
    [InlineData(@"C:relative", false)]
    public void IsAbsolute(string input, bool expected)
    {
        Assert.Equal(expected, PathParser.IsAbsolute(input));
    }

    [Fact]
    public void Duplicates_DetectedCaseInsensitivelyAfterNormalize()
    {
        var entries = PathParser.Split(@"C:\A\;c:\a;C:\B");
        var groups = entries.GroupBy(PathParser.NormalizeForCompare).Where(g => g.Count() > 1).ToList();
        Assert.Single(groups);
        Assert.Equal(@"C:\A", groups[0].Key.TrimEnd('\\'));
    }
}
