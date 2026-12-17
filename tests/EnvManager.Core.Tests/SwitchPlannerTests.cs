using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnvManager.Core.Environment;
using EnvManager.Core.Tools;
using Xunit;

namespace EnvManager.Core.Tests;

public class SwitchPlannerTests
{
    private static readonly ToolSpec Java = ToolCatalog.Switchable.First(s => s.Key == "java");

    [Fact]
    public void Plan_RemovesOtherVersionBins_KeepsUnknown_InsertsTargetFirst()
    {
        var entries = new List<string> { @"C:\Windows", @"%JAVA_HOME%\bin", @"C:\tools\bin" };
        var plan = SwitchPlanner.Plan(
            Java, @"C:\jdk21",
            allRoots: [@"C:\jdk17", @"C:\jdk21"],
            userPathEntries: entries,
            pathKind: EnvVarKind.ExpandString,
            pathRawValue: string.Join(";", entries),
            userHomeOld: @"C:\jdk17",
            mergedLookup: n => n == "JAVA_HOME" ? @"C:\jdk17" : null);

        Assert.NotNull(plan);
        Assert.True(plan!.HomeChanged);
        Assert.True(plan.PathChanged);
        Assert.Equal([@"%JAVA_HOME%\bin"], plan.RemovedDirs);
        Assert.Equal([@"C:\jdk21\bin"], plan.AddedDirs);
        Assert.Equal(@"C:\jdk21\bin;C:\Windows;C:\tools\bin", plan.PathNew.Value);

        var changes = plan.ToChanges();
        Assert.Equal(2, changes.Count);
        Assert.All(changes, c => Assert.Equal(EnvVarScope.User, c.Scope));
        Assert.Equal("JAVA_HOME", changes[0].Name);
        Assert.Equal(@"C:\jdk17", changes[0].Old!.Value);
        Assert.Equal("Path", changes[1].Name);
    }

    [Fact]
    public void Plan_AlreadyActive_ReturnsNull()
    {
        var entries = new List<string> { @"C:\jdk21\bin", @"C:\Windows" };
        var plan = SwitchPlanner.Plan(
            Java, @"C:\jdk21", [@"C:\jdk21"], entries,
            EnvVarKind.ExpandString, string.Join(";", entries), @"C:\jdk21",
            _ => null);
        Assert.Null(plan);
    }

    [Fact]
    public void Plan_HomeAlreadyTarget_PathMissing_OnlyPathChange()
    {
        var entries = new List<string> { @"C:\Windows" };
        var plan = SwitchPlanner.Plan(
            Java, @"C:\jdk21\", [@"C:\jdk21"], entries,
            EnvVarKind.ExpandString, "C:\\Windows", @"C:\jdk21", _ => null);
        Assert.NotNull(plan);
        Assert.False(plan!.HomeChanged);
        Assert.True(plan.PathChanged);
        Assert.Single(plan.ToChanges());
    }

    [Fact]
    public void Plan_NoUserPathVariable_PathOldIsNull()
    {
        var plan = SwitchPlanner.Plan(
            Java, @"C:\jdk21", [@"C:\jdk21"], [],
            EnvVarKind.ExpandString, pathRawValue: null, userHomeOld: null, mergedLookup: _ => null);
        Assert.NotNull(plan);
        Assert.Null(plan!.PathOld);
        Assert.True(plan.HomeChanged);
        Assert.True(plan.PathChanged);
    }

    [Fact]
    public void Plan_SystemScope_ChangesTargetMachineVariables()
    {
        var entries = new List<string> { @"C:\jdk17\bin", @"C:\Windows" };
        var plan = SwitchPlanner.Plan(
            Java, @"C:\jdk21", [@"C:\jdk17", @"C:\jdk21"], entries,
            EnvVarKind.ExpandString, string.Join(";", entries), @"C:\jdk17",
            n => n == "JAVA_HOME" ? @"C:\jdk17" : null,
            scope: EnvVarScope.System);
        Assert.NotNull(plan);
        Assert.Equal(EnvVarScope.System, plan!.Scope);
        var changes = plan.ToChanges();
        Assert.Equal(2, changes.Count);
        Assert.All(changes, c => Assert.Equal(EnvVarScope.System, c.Scope));
    }

    [Fact]
    public void Scanner_FindsVersions_SortsByVersionDesc()
    {
        var ctx = new ToolDetectionContext
        {
            LookupVar = _ => null,
            PathDirs = [],
            Fs = new Fs(),
            Runner = new Runner(),
            CommonRoots = [@"C:\PF"],
        };
        var list = VersionScanner.Scan(Java, ctx);
        Assert.Equal(2, list.Count);
        Assert.Equal("21.0.2", list[0].Version);
        Assert.Equal(@"C:\PF\Java\jdk-21", list[0].Root);
    }

    private sealed class Fs : IFileSystemProbe
    {
        private static readonly string[] Dirs =
        [
            @"C:\PF\Java", @"C:\PF\Java\jdk-17", @"C:\PF\Java\jdk-17\bin",
            @"C:\PF\Java\jdk-21", @"C:\PF\Java\jdk-21\bin",
        ];

        private static readonly string[] Exes =
        [
            @"C:\PF\Java\jdk-17\bin\java.exe", @"C:\PF\Java\jdk-21\bin\java.exe",
        ];

        public bool FileExists(string path) => Exes.Contains(path, StringComparer.OrdinalIgnoreCase);
        public bool DirectoryExists(string path) => Dirs.Contains(path, StringComparer.OrdinalIgnoreCase);
        public DateTime LastWriteTime(string path) => DateTime.UtcNow;

        public IReadOnlyList<string> ListDirectories(string path) =>
            Dirs.Where(d => string.Equals(Path.GetDirectoryName(d), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                .ToList();
    }

    private sealed class Runner : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> args, int timeoutMs,
            IReadOnlyDictionary<string, string?>? env = null)
        {
            var v = fileName.Contains("jdk-21", StringComparison.OrdinalIgnoreCase) ? "21.0.2" : "17.0.9";
            return new ProcessResult(false, 0, "", $"openjdk version \"{v}\" 2024-01-01");
        }
    }
}
