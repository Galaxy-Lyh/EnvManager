using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.Environment;
using Xunit;

namespace EnvManager.Core.Tests;

public class PathCleanerTests
{
    private static readonly Dictionary<string, string?> Vars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GONE"] = null,
    };

    private static string? Lookup(string name) => Vars.GetValueOrDefault(name);

    private static Func<string, bool?> Exists(params string[] live) =>
        p => live.Contains(p, StringComparer.OrdinalIgnoreCase) ? (bool?)true : (bool?)false;

    [Fact]
    public void Duplicate_KeepsFirst_AndSelected()
    {
        var diag = PathAnalyzer.Analyze([@"C:\a", @"C:\a\"], [], Lookup, Exists(@"C:\a"));
        var sug = PathCleaner.Suggest(diag);
        Assert.Single(sug);
        Assert.Equal(CleanKind.Duplicate, sug[0].Kind);
        Assert.Equal(1, sug[0].Index); // 只建议删第二条,保留第一条
        Assert.True(sug[0].DefaultSelected);
    }

    [Fact]
    public void Blank_And_Missing_Selected()
    {
        var diag = PathAnalyzer.Analyze(["", @"C:\gone"], [], Lookup, Exists());
        var sug = PathCleaner.Suggest(diag);
        Assert.Equal(2, sug.Count);
        Assert.Equal(CleanKind.Blank, sug[0].Kind);
        Assert.True(sug[0].DefaultSelected);
        Assert.Equal(CleanKind.Missing, sug[1].Kind);
        Assert.True(sug[1].DefaultSelected);
    }

    [Fact]
    public void Uncertain_NotSuggested()
    {
        var diag = PathAnalyzer.Analyze([@"\\srv\share"], [], Lookup, _ => null);
        Assert.Empty(PathCleaner.Suggest(diag));
    }

    [Fact]
    public void Unresolved_NotSuggested()
    {
        var diag = PathAnalyzer.Analyze([@"%GONE%\bin"], [], Lookup, Exists());
        Assert.Empty(PathCleaner.Suggest(diag));
    }

    [Fact]
    public void Unc_And_ProgramFiles_Missing_NotSelectedByDefault()
    {
        var diag = PathAnalyzer.Analyze(
            [@"\\srv\old", @"C:\Program Files\Gone\bin", @"C:\Users\me\tools\gone"],
            [], Lookup, Exists());
        var sug = PathCleaner.Suggest(diag);
        Assert.Equal(3, sug.Count);
        Assert.False(sug[0].DefaultSelected); // UNC
        Assert.False(sug[1].DefaultSelected); // Program Files
        Assert.True(sug[2].DefaultSelected); // 普通目录
    }

    [Fact]
    public void UserDupAcrossSystem_Flagged()
    {
        var diag = PathAnalyzer.Analyze([@"C:\a"], [@"C:\A"], Lookup, Exists(@"C:\a"));
        var sug = PathCleaner.Suggest(diag);
        Assert.Single(sug);
        Assert.Equal(EnvVarScope.User, sug[0].Scope);
        Assert.Equal(CleanKind.Duplicate, sug[0].Kind);
    }
}
