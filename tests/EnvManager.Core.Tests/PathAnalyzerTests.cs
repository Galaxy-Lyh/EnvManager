using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.Environment;
using Xunit;

namespace EnvManager.Core.Tests;

public class PathAnalyzerTests
{
    private static readonly Dictionary<string, string?> Vars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SystemRoot"] = @"C:\Windows",
        ["GONE"] = null,
        ["A"] = "%A%",
    };

    private static Func<string, bool?> Exists(params string[] live) =>
        p => live.Contains(p, StringComparer.OrdinalIgnoreCase) ? (bool?)true : (bool?)false;

    private static string? Lookup(string name) => Vars.GetValueOrDefault(name);

    [Fact]
    public void Blank_Flagged()
    {
        var r = PathAnalyzer.Analyze(["", "  "], [], Lookup, Exists());
        Assert.All(r, d => Assert.Equal(PathIssue.Blank, d.Issue));
    }

    [Fact]
    public void Unresolved_Flagged_NotMissing()
    {
        var r = PathAnalyzer.Analyze([@"%GONE%\bin"], [], Lookup, Exists());
        Assert.Equal(PathIssue.Unresolved, r[0].Issue);
        Assert.Equal(["GONE"], r[0].UnresolvedVariables);
    }

    [Fact]
    public void Cycle_Flagged()
    {
        var r = PathAnalyzer.Analyze([@"%A%\x"], [], Lookup, Exists());
        Assert.Equal(PathIssue.Cycle, r[0].Issue);
    }

    [Fact]
    public void Relative_Flagged()
    {
        var r = PathAnalyzer.Analyze([@"tools\bin"], [], Lookup, Exists());
        Assert.Equal(PathIssue.Relative, r[0].Issue);
    }

    [Fact]
    public void Quoted_ValidPath_FlaggedQuoted()
    {
        // 引号包裹但展开后存在 → Quoted(而非 Missing)
        var r = PathAnalyzer.Analyze([@"""C:\live"""], [], Lookup, Exists(@"C:\live"));
        Assert.Equal(PathIssue.Quoted, r[0].Issue);
        Assert.Equal(@"C:\live", r[0].Expanded);
    }

    [Fact]
    public void Quoted_MissingPath_FlaggedMissing()
    {
        // 引号内目录不存在 → 问题优先级高于 Quoted
        var r = PathAnalyzer.Analyze([@"""C:\nope"""], [], Lookup, Exists(@"C:\live"));
        Assert.Equal(PathIssue.Missing, r[0].Issue);
    }

    [Fact]
    public void ExpandedVariable_ResolvesThenChecks()
    {
        var r = PathAnalyzer.Analyze([@"%SystemRoot%\system32"], [], Lookup, Exists(@"C:\Windows\system32"));
        Assert.Equal(PathIssue.Ok, r[0].Issue);
        Assert.Equal(@"C:\Windows\system32", r[0].Expanded);
    }

    [Fact]
    public void MissingDirectory_Flagged()
    {
        var r = PathAnalyzer.Analyze([@"C:\nope"], [], Lookup, Exists());
        Assert.Equal(PathIssue.Missing, r[0].Issue);
    }

    [Fact]
    public void Uncertain_NotReportedAsMissing()
    {
        var r = PathAnalyzer.Analyze([@"\\nas\share"], [], Lookup, _ => null);
        Assert.Equal(PathIssue.Uncertain, r[0].Issue);
    }

    [Fact]
    public void Duplicate_WithinAndAcrossScopes_SystemFirst()
    {
        var r = PathAnalyzer.Analyze([@"C:\Tools", @"c:\tools\"], [@"C:\Tools"], Lookup, Exists(@"C:\Tools"));
        Assert.Equal(PathIssue.Ok, r[0].Issue);
        Assert.Equal(PathIssue.Duplicate, r[1].Issue);
        Assert.Equal(PathIssue.Duplicate, r[2].Issue);
        Assert.Equal(EnvVarScope.User, r[2].Scope);
    }

    [Fact]
    public void NoExistsChecker_AbsolutePaths_Ok()
    {
        var r = PathAnalyzer.Analyze([@"C:\whatever"], [], Lookup);
        Assert.Equal(PathIssue.Ok, r[0].Issue);
    }

    // ---------- MissingSystemStandardDirs ----------

    [Fact]
    public void MissingSystemStandardDirs_ReportsAbsentLiveDirs_InStandardOrder()
    {
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Windows", @"C:\Windows\system32", @"C:\Windows\System32\Wbem",
            @"C:\Windows\System32\WindowsPowerShell\v1.0", @"C:\Windows\System32\OpenSSH",
        };
        var missing = PathAnalyzer.MissingSystemStandardDirs(
            [@"C:\Windows"], Lookup, p => live.Contains(p.TrimEnd('\\')));
        Assert.Equal(
        [
            @"%SystemRoot%\system32",
            @"%SystemRoot%\System32\Wbem",
            @"%SystemRoot%\System32\WindowsPowerShell\v1.0\",
            @"%SystemRoot%\System32\OpenSSH\",
        ], missing);
    }

    [Fact]
    public void MissingSystemStandardDirs_AllPresent_Empty()
    {
        var missing = PathAnalyzer.MissingSystemStandardDirs(
            PathAnalyzer.SystemPathStandardDirs, Lookup, _ => true);
        Assert.Empty(missing);
    }

    [Fact]
    public void MissingSystemStandardDirs_NotOnDisk_Ignored()
    {
        // OpenSSH 目录磁盘上不存在(未安装)→ 不应建议添加
        var missing = PathAnalyzer.MissingSystemStandardDirs(
            [], Lookup, p => !p.Contains("OpenSSH", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(@"%SystemRoot%\System32\OpenSSH\", missing);
        Assert.Contains(@"%SystemRoot%\system32", missing);
    }
}
