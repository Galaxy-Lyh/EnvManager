using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.Core.Config;
using EnvManager.Core.Environment;
using Xunit;

namespace EnvManager.Core.Tests;

public class ConfigTests
{
    private static EnvVarEntry Var(string name, string value,
        EnvVarKind kind = EnvVarKind.String, EnvVarScope scope = EnvVarScope.User) =>
        new() { Name = name, RawValue = value, Kind = kind, Scope = scope };

    // ---------- Build ----------

    [Fact]
    public void Build_SkipsUnsupportedKinds()
    {
        var doc = ConfigDocument.Build(
            [Var("A", "1"), Var("D", "x", EnvVarKind.DWord), Var("M", "y", EnvVarKind.MultiString)],
            includeSensitive: false);
        Assert.Single(doc.Variables);
        Assert.Equal("A", doc.Variables[0].Name);
    }

    [Fact]
    public void Build_ExcludesSensitiveByDefault()
    {
        var doc = ConfigDocument.Build(
            [Var("AWS_SECRET_KEY", "sk"), Var("MY_TOOL", "ok")], includeSensitive: false);
        Assert.Single(doc.Variables);
        Assert.Equal("MY_TOOL", doc.Variables[0].Name);

        var withSensitive = ConfigDocument.Build(
            [Var("AWS_SECRET_KEY", "sk")], includeSensitive: true);
        Assert.Single(withSensitive.Variables);
    }

    [Fact]
    public void Build_MapsScopeAndKind()
    {
        var doc = ConfigDocument.Build(
            [Var("P", @"%JAVA_HOME%\bin", EnvVarKind.ExpandString, EnvVarScope.System)],
            includeSensitive: false);
        Assert.Equal("system", doc.Variables[0].Scope);
        Assert.Equal("REG_EXPAND_SZ", doc.Variables[0].Kind);
    }

    // ---------- Parse ----------

    [Fact]
    public void Parse_RoundTripsBuildOutput()
    {
        var entries = new[]
        {
            Var("JAVA_HOME", @"C:\Java\jdk-21", EnvVarKind.ExpandString),
            Var("MAVEN_OPTS", "-Xmx1g", EnvVarKind.String, EnvVarScope.System),
        };
        var json = ConfigDocument.Build(entries, includeSensitive: false).ToJson();
        var parsed = ConfigDocument.Parse(json);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(entries[0], parsed[0]);
        Assert.Equal(entries[1], parsed[1]);
    }

    [Fact]
    public void Parse_RejectsInvalidJson()
    {
        Assert.Throws<ConfigException>(() => ConfigDocument.Parse("{ not json"));
    }

    [Fact]
    public void Parse_RejectsUnsupportedSchema()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigDocument.Parse(
            """{"schemaVersion":99,"variables":[]}"""));
        Assert.Equal(ConfigErrorKind.UnsupportedSchema, ex.Kind);
    }

    [Fact]
    public void Parse_RejectsBadName()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigDocument.Parse(
            """{"SchemaVersion":1,"Variables":[{"Scope":"user","Name":"A=B","Kind":"REG_SZ","Value":"x"}]}"""));
        Assert.Equal(ConfigErrorKind.InvalidName, ex.Kind);
    }

    [Fact]
    public void Parse_RejectsBadKindAndScope()
    {
        var kind = Assert.Throws<ConfigException>(() => ConfigDocument.Parse(
            """{"SchemaVersion":1,"Variables":[{"Scope":"user","Name":"A","Kind":"REG_DWORD","Value":"1"}]}"""));
        Assert.Equal(ConfigErrorKind.InvalidKind, kind.Kind);

        var scope = Assert.Throws<ConfigException>(() => ConfigDocument.Parse(
            """{"SchemaVersion":1,"Variables":[{"Scope":"machine","Name":"A","Kind":"REG_SZ","Value":"x"}]}"""));
        Assert.Equal(ConfigErrorKind.InvalidScope, scope.Kind);
    }

    [Fact]
    public void Parse_RejectsDuplicateNames()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigDocument.Parse(
            """{"SchemaVersion":1,"Variables":[{"Scope":"user","Name":"Path","Kind":"REG_SZ","Value":"a"},{"Scope":"user","Name":"PATH","Kind":"REG_SZ","Value":"b"}]}"""));
        Assert.Equal(ConfigErrorKind.Duplicate, ex.Kind);
    }

    [Fact]
    public void Parse_RejectsOversizedDocument()
    {
        var huge = new string('a', ConfigDocument.MaxDocumentBytes + 1);
        var json = ConfigDocument.Build([Var("A", huge)], includeSensitive: true).ToJson();
        var ex = Assert.Throws<ConfigException>(() => ConfigDocument.Parse(json));
        Assert.Equal(ConfigErrorKind.TooLarge, ex.Kind);
    }

    // ---------- MergePathEntries ----------

    [Fact]
    public void MergePath_KeepsExistingOrderAndAppendsMissing()
    {
        var merged = ConfigDocument.MergePathEntries(@"C:\a;C:\b", @"C:\b;C:\c;C:\d");
        Assert.Equal(@"C:\a;C:\b;C:\c;C:\d", merged);
    }

    [Fact]
    public void MergePath_ComparesNormalizedCaseInsensitive()
    {
        // 现有条目原样保留(含末尾反斜杠),仅按归一化结果去重
        var merged = ConfigDocument.MergePathEntries(@"C:\Tools\", @"c:\tools;C:\New");
        Assert.Equal(@"C:\Tools\;C:\New", merged);
    }

    [Fact]
    public void MergePath_EmptyExisting()
    {
        Assert.Equal(@"C:\x;C:\y", ConfigDocument.MergePathEntries(null, @"C:\x;C:\y"));
    }

    // ---------- Planner ----------

    private static readonly EnvVarEntry LivePath =
        Var("Path", @"C:\a;C:\b", EnvVarKind.ExpandString, EnvVarScope.User);

    [Fact]
    public void Plan_CreatesMissingVariables()
    {
        var plan = ConfigImportPlanner.Plan([Var("NEW", "v")], [], ImportStrategy.Skip);
        Assert.Single(plan);
        Assert.Equal(ImportAction.Create, plan[0].Action);
        Assert.NotNull(plan[0].Change);
        Assert.Null(plan[0].Change!.Old);
    }

    [Fact]
    public void Plan_NoChangeWhenIdentical()
    {
        var plan = ConfigImportPlanner.Plan([Var("NEW", "v")], [Var("NEW", "v")], ImportStrategy.Overwrite);
        Assert.Equal(ImportAction.NoChange, plan[0].Action);
        Assert.Null(plan[0].Change);
    }

    [Fact]
    public void Plan_SkipVsOverwrite()
    {
        var doc = new[] { Var("T", "new") };
        var live = new[] { Var("T", "old") };

        var skip = ConfigImportPlanner.Plan(doc, live, ImportStrategy.Skip);
        Assert.Equal(ImportAction.Skipped, skip[0].Action);

        var ow = ConfigImportPlanner.Plan(doc, live, ImportStrategy.Overwrite);
        Assert.Equal(ImportAction.Update, ow[0].Action);
        Assert.Equal("new", ow[0].Change!.New!.Value);
        Assert.Equal("old", ow[0].Change!.Old!.Value);
    }

    [Fact]
    public void Plan_PathMergeProducesMergedValue()
    {
        var doc = new[] { Var("Path", @"C:\b;C:\c", EnvVarKind.ExpandString, EnvVarScope.User) };
        var plan = ConfigImportPlanner.Plan(doc, [LivePath], ImportStrategy.PathMerge);
        Assert.Equal(ImportAction.PathMerge, plan[0].Action);
        Assert.Equal(@"C:\a;C:\b;C:\c", plan[0].Change!.New!.Value);
        // 合并写入沿用注册表现有类型,避免把 REG_EXPAND_SZ 降级
        Assert.Equal(EnvVarKind.ExpandString, plan[0].Change!.New!.Kind);
    }

    [Fact]
    public void Plan_PathMergeNoNewEntriesMeansNoChange()
    {
        var doc = new[] { Var("Path", @"C:\b", EnvVarKind.ExpandString, EnvVarScope.User) };
        var plan = ConfigImportPlanner.Plan(doc, [LivePath], ImportStrategy.PathMerge);
        Assert.Equal(ImportAction.NoChange, plan[0].Action);
    }

    [Fact]
    public void Plan_PathMergeStrategyStillOverwritesOtherVariables()
    {
        var doc = new[] { Var("T", "new") };
        var live = new[] { Var("T", "old") };
        var plan = ConfigImportPlanner.Plan(doc, live, ImportStrategy.PathMerge);
        Assert.Equal(ImportAction.Update, plan[0].Action);
    }
}
