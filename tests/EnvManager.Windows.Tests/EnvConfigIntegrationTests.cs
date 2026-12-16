using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using EnvManager.App.Services;
using EnvManager.Core.Config;
using EnvManager.Core.Environment;
using EnvManager.Core.Settings;
using EnvManager.Windows;

namespace EnvManager.Windows.Tests;

/// <summary>
/// 第 20 步功能的真机集成测试:以当前机器真实注册表数据走
/// 导出 → 解析 → 计划 → 合并 全链路,并验证诊断包与设置持久化。
/// </summary>
public class EnvConfigIntegrationTests
{
    private static readonly RegistryEnvironmentRepository Repo = new();

    private static (List<EnvVarEntry> All, InteractiveUserResult User) ReadLive()
    {
        var user = InteractiveUserResolver.Resolve();
        var all = new List<EnvVarEntry>(Repo.ReadSystemVariables());
        if (user.Success && user.Sid is not null)
        {
            all.AddRange(Repo.ReadUserVariables(user.Sid));
        }

        return (all, user);
    }

    [Fact]
    public void RealRegistry_ExportRoundTrip_PreservesValues()
    {
        var (live, _) = ReadLive();
        var json = ConfigDocument.Build(live, includeSensitive: false).ToJson();
        var parsed = ConfigDocument.Parse(json);

        Assert.NotEmpty(parsed);
        foreach (var p in parsed)
        {
            Assert.False(EnvVarSecurity.IsSensitiveName(p.Name));
            var origin = live.Single(e => e.Scope == p.Scope
                && string.Equals(e.Name, p.Name, System.StringComparison.Ordinal));
            Assert.Equal(origin.Kind, p.Kind);
            Assert.Equal(origin.RawValue, p.RawValue);
        }
    }

    [Fact]
    public void RealRegistry_PlanAgainstSameSnapshot_IsAllNoChange()
    {
        var (live, _) = ReadLive();
        var docVars = ConfigDocument.Parse(ConfigDocument.Build(live, includeSensitive: false).ToJson());
        foreach (var strategy in new[] { ImportStrategy.Skip, ImportStrategy.Overwrite, ImportStrategy.PathMerge })
        {
            var plan = ConfigImportPlanner.Plan(docVars, live, strategy);
            Assert.All(plan, item => Assert.Equal(ImportAction.NoChange, item.Action));
        }
    }

    [Fact]
    public void RealPath_MergeWithItself_IsIdempotent()
    {
        var (live, _) = ReadLive();
        var path = live.FirstOrDefault(e => string.Equals(e.Name, "Path", System.StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(path);
        var merged = ConfigDocument.MergePathEntries(path!.RawValue, path.RawValue);
        Assert.Equal(path.RawValue, merged);
    }

    [Fact]
    public void RealRegistry_Plan_CreateAndOverwriteDetected()
    {
        var (live, _) = ReadLive();
        var fake = new List<EnvVarEntry>(live);
        // 注入一个不存在的变量 + 篡改一个已有变量的值
        fake.Add(new EnvVarEntry
        {
            Name = "__EM_TEST_MISSING__",
            RawValue = "x",
            Kind = EnvVarKind.String,
            Scope = EnvVarScope.User,
        });
        var docVars = ConfigDocument.Parse(ConfigDocument.Build(fake, includeSensitive: true).ToJson());
        var tampered = docVars.First(d => !string.Equals(d.Name, "__EM_TEST_MISSING__", System.StringComparison.Ordinal)
            && d.Kind == EnvVarKind.String && d.RawValue.Length > 0);
        var idx = docVars.FindIndex(d => d.Name == tampered.Name && d.Scope == tampered.Scope);
        docVars[idx] = tampered with { RawValue = tampered.RawValue + "_TAMPERED_" };

        var ow = ConfigImportPlanner.Plan(docVars, live, ImportStrategy.Overwrite);
        Assert.Contains(ow, p => p.Action == ImportAction.Create
            && p.Doc.Name == "__EM_TEST_MISSING__");
        Assert.Contains(ow, p => p.Action == ImportAction.Update);

        var skip = ConfigImportPlanner.Plan(docVars, live, ImportStrategy.Skip);
        Assert.Contains(skip, p => p.Action == ImportAction.Create
            && p.Doc.Name == "__EM_TEST_MISSING__");
        Assert.DoesNotContain(skip, p => p.Action == ImportAction.Update);
    }

    [Fact]
    public void SettingsStore_Favorites_RoundTrip()
    {
        var original = SettingsStore.Load();
        var key = "user|__EM_TEST_FAV__";
        try
        {
            var s = SettingsStore.Load();
            s.Favorites = [.. s.Favorites, key];
            SettingsStore.Save(s);

            var reloaded = SettingsStore.Load();
            Assert.Contains(key, reloaded.Favorites);
        }
        finally
        {
            var restore = SettingsStore.Load();
            restore.Favorites = original.Favorites;
            SettingsStore.Save(restore);
        }

        Assert.DoesNotContain(key, SettingsStore.Load().Favorites);
    }

    [Fact]
    public void DiagnosticsPackage_BuildsZip_WithExpectedEntries_NoSecrets()
    {
        var (live, user) = ReadLive();
        using var ms = new MemoryStream();
        DiagnosticsPackage.Build(ms, user, Repo);
        ms.Position = 0;

        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.Name).ToList();
        Assert.Contains("info.txt", names);
        Assert.Contains("settings.json", names);
        Assert.Contains("path-issues.txt", names);

        var info = ReadEntry(zip, "info.txt");
        Assert.Contains("EnvManager 版本", info);
        Assert.Contains("交互用户", info);

        var settingsText = ReadEntry(zip, "settings.json");
        Assert.Contains("Favorites:", settingsText);

        // 诊断包不得包含任何敏感变量的原始值
        foreach (var sensitive in live.Where(e => EnvVarSecurity.IsSensitiveName(e.Name) && e.RawValue.Length > 6))
        {
            var combined = info + settingsText + ReadEntry(zip, "path-issues.txt");
            Assert.DoesNotContain(sensitive.RawValue, combined);
        }
    }

    private static string ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.Entries.First(e => e.Name == name);
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
