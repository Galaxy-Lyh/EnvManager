using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.App.Views;
using EnvManager.Core.Environment;
using EnvManager.Core.Install;
using EnvManager.Core.Settings;
using EnvManager.Core.Tools;
using EnvManager.Windows;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>版本页:扫描已装版本(HOME + 常见目录 + 受管目录),一键切换 = 最小变更事务(可撤销);
/// 并支持从官方源下载/校验/解压安装新版本(第 18 步)。</summary>
public partial class VersionsViewModel : ObservableObject
{
    private static readonly HttpClient Http = CreateHttp();

    /// <summary>版本管理页展示全部可管理工具:可切换组(Java/Maven/Node)+ 仅下载组(Git/MySQL/FFmpeg)。</summary>
    private static readonly ToolSpec[] AllSpecs = [.. ToolCatalog.Switchable, .. ToolCatalog.Downloadable];

    private readonly InteractiveUserResult _user;
    private readonly IEnvironmentRepository _repository;
    private readonly EnvTransactionRunner _runner;
    private ToolEnvSnapshot? _snap;
    private readonly Dictionary<string, List<InstalledVersion>> _cache = new();
    private readonly ToolInstaller _installer;
    private readonly ToolUninstaller _uninstaller;
    private bool _uninstallBusy;

    public ObservableCollection<ToolGroupCard> Groups { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _scanning;

    [ObservableProperty]
    private string? _warning;

    public VersionsViewModel(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        _user = user;
        _repository = repository;
        _runner = runner;
        var commonData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData);
        var dl = SettingsStore.Load().DownloadDirectory;
        var downloads = string.IsNullOrWhiteSpace(dl)
            ? DefaultDownloadFolder(commonData)
            : Path.Combine(dl!, "tools");
        _installer = new ToolInstaller(
            Http,
            ManagedPaths.ToolsRoot,
            downloads,
            ManagedPaths.LegacyToolsRoot);
        _uninstaller = new ToolUninstaller(_installer,
            new[] { downloads, string.IsNullOrWhiteSpace(dl) ? "" : dl! });
        UiResources.LanguageChanged += RebuildCards;
        _ = ScanAsync();
    }

    /// <summary>默认下载位置:交互用户的"下载"文件夹(提权进程下 UserProfile 可能是管理员,需按 SID 解析)。</summary>
    internal static string DefaultDownloadFolder(string commonData)
    {
        var sid = App.InteractiveUser?.Success == true ? App.InteractiveUser.Sid : null;
        var profile = sid is not null ? ProfilePathResolver.Resolve(sid) : null;
        var downloads = profile is not null
            ? Path.Combine(profile, "Downloads")
            : System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        return Directory.Exists(downloads) ? downloads : Path.Combine(commonData, "EnvManager", "downloads");
    }

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        // search.maven.org 会拒绝空 UA 并对非浏览器 UA 限流,故使用浏览器风格标识
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) EnvManager/0.1");
        return c;
    }

    public bool HasWarning => !string.IsNullOrEmpty(Warning);
    public bool IsIdle => !Scanning;

    [RelayCommand]
    private Task RescanAsync() => ScanAsync();

    private async Task ScanAsync()
    {
        Scanning = true;
        Warning = null;
        OnPropertyChanged(nameof(HasWarning));
        try
        {
            var snap = await ToolContextFactory.CreateAsync(_user, _repository);
            _snap = snap;
            foreach (var spec in AllSpecs)
            {
                _cache[spec.Key] = await Task.Run(() => VersionScanner.Scan(spec, snap.Ctx));
            }

            RebuildCards();
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("vrScanFailed")}: {ex.Message}");
            Log.Error(ex, "版本扫描失败");
        }
        finally
        {
            Scanning = false;
        }
    }

    private void RebuildCards()
    {
        var snap = _snap;
        if (snap is null)
        {
            return;
        }

        Groups.Clear();
        foreach (var spec in AllSpecs)
        {
            var versions = _cache.GetValueOrDefault(spec.Key) ?? [];
            var homeMerged = snap.Ctx.LookupVar(spec.HomeVar);
            var group = new ToolGroupCard(spec)
            {
                HomeText = string.IsNullOrWhiteSpace(homeMerged)
                    ? ""
                    : $"{spec.HomeVar} = {homeMerged}",
            };

            // 当前命令实际命中的目录(系统 → 用户 PATH)
            var res = CommandResolver.Resolve(
                spec.ExeName,
                PathParser.Split(snap.SystemPath?.RawValue),
                PathParser.Split(snap.UserPath?.RawValue),
                snap.Ctx.LookupVar,
                SafeFileExists);
            var winnerDir = res.Winner is null ? null : PathParser.NormalizeForCompare(res.Winner.Directory);

            foreach (var v in versions)
            {
                var binNorm = PathParser.NormalizeForCompare(spec.BinDir(v.Root));
                var isHome = !string.IsNullOrWhiteSpace(homeMerged)
                    && PathParser.NormalizeForCompare(homeMerged!) == PathParser.NormalizeForCompare(v.Root);
                var isManaged = _installer.IsManagedRoot(v.Root);
                group.Versions.Add(new VersionRow(v, winnerDir == binNorm, isHome, isManaged,
                    isManaged || _uninstaller.FindEntry(v.Root) is not null));
            }

            if (spec.Key == "node")
            {
                var managers = CommandResolver.DetectManagers(snap.Ctx.LookupVar, SafeFileExists);
                group.ManagerWarning = managers.Count == 0
                    ? null
                    : string.Format(UiResources.T("vrHintNvm"), string.Join(", ", managers.Select(m => m.Name)));
            }

            group.AddRequested = () => AddVersionAsync(group);
            group.SwitchRequested = row => SwitchAsync(group, row);
            group.DownloadNewRequested = () => DownloadNewAsync(group);
            group.UninstallRequested = (g, row) => UninstallAsync(g, row);
            Groups.Add(group);
        }
    }

    /// <summary>"下载新版本"弹出独立安装窗口(与环境检测页一致):选版本/下载源/作用域 → 下载安装。</summary>
    private async Task DownloadNewAsync(ToolGroupCard group)
    {
        var dlg = new ToolInstallDialog(group.Spec, _user, _repository, _runner)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
        };
        if (dlg.ShowDialog() == true)
        {
            SetWarning(dlg.ResultNote ?? string.Format(UiResources.T("diDone"), group.Spec.Name, dlg.InstalledVersion));
            await ScanAsync();
        }
    }

    private async Task AddVersionAsync(ToolGroupCard group)
    {
        var snap = _snap;
        if (snap is null)
        {
            return;
        }

        var spec = group.Spec;
        // 目录选择框代替手输路径:默认打开到已装版本的父目录(无则 Program Files)
        var initial = group.Versions.Count > 0
            ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(group.Versions[0].Root))
            : System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles);
        string? picked;
        try
        {
            picked = ShellFolderPicker.Pick(string.Format(UiResources.T("vrAddPickTitle"), spec.Name), initial);
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("vrAddPickFailed")}: {ex.Message}");
            Log.Error(ex, "打开文件夹选择框失败");
            return;
        }

        if (picked is null)
        {
            return;
        }

        var root = picked.TrimEnd('\\');
        if (root.Length == 0 || !Directory.Exists(root) || !File.Exists(Path.Combine(root, spec.ExeRelPath)))
        {
            SetWarning(string.Format(UiResources.T("vrAddInvalid"), spec.ExeRelPath));
            return;
        }

        if (group.Versions.Any(r => PathParser.NormalizeForCompare(r.Root) == PathParser.NormalizeForCompare(root)))
        {
            SetWarning(UiResources.T("vrAddDup"));
            return;
        }

        var rx = new System.Text.RegularExpressions.Regex(
            spec.VersionPattern, System.Text.RegularExpressions.RegexOptions.Compiled);
        var (_, version) = await Task.Run(() =>
        {
            var r = snap.Ctx.Runner.Run(Path.Combine(root, spec.ExeRelPath), [spec.VersionArg],
                ToolDetectionContext.VersionTimeoutMs);
            var m = rx.Match(r.Combined);
            return (r, m.Success ? m.Groups[1].Value : (string?)null);
        });

        var installed = new InstalledVersion { Root = root, Version = version };
        if (!_cache.TryGetValue(spec.Key, out var cached))
        {
            cached = [];
            _cache[spec.Key] = cached;
        }

        cached.Add(installed);
        group.Versions.Add(new VersionRow(installed, false,
            PathParser.NormalizeForCompare(snap.Ctx.LookupVar(spec.HomeVar) ?? "") == PathParser.NormalizeForCompare(root),
            _installer.IsManagedRoot(root), _installer.IsManagedRoot(root)));
        Log.Information("手动添加 {Tool} 安装目录:{Root}", spec.Name, root);
    }

    private async Task SwitchAsync(ToolGroupCard group, VersionRow row)
    {
        var snap = _snap;
        if (snap is null)
        {
            return;
        }

        if (!_user.Success || _user.Sid is null)
        {
            SetWarning(UiResources.T("vrNoUser"));
            return;
        }

        var spec = group.Spec;
        // 作用域跟随当前 HOME 的实际写入位置(系统级 HOME → 系统级切换,否则用户级)
        var toSystem = !string.IsNullOrWhiteSpace(snap.SystemVar(spec.HomeVar));
        var scope = toSystem ? EnvVarScope.System : EnvVarScope.User;
        var pathEntry = toSystem ? snap.SystemPath : snap.UserPath;
        var homeOld = toSystem ? snap.SystemVar(spec.HomeVar) : snap.UserVar(spec.HomeVar);
        var plan = SwitchPlanner.Plan(
            spec, row.V.Root,
            group.Versions.Select(r => r.V.Root).ToList(),
            PathParser.Split(pathEntry?.RawValue),
            pathEntry?.Kind ?? EnvVarKind.ExpandString,
            pathEntry?.RawValue,
            homeOld,
            snap.Ctx.LookupVar, scope);
        if (plan is null)
        {
            SetWarning(UiResources.T("vrAlreadyActive"));
            return;
        }

        var sections = new List<ConfirmDialog.Section>();
        if (plan.HomeChanged)
        {
            sections.Add(new ConfirmDialog.Section(UiResources.T("vrLblHome"),
                $"{plan.HomeOld ?? "—"} → {plan.TargetHome}", true));
        }

        if (plan.PathChanged)
        {
            foreach (var d in plan.RemovedDirs)
            {
                sections.Add(new ConfirmDialog.Section("", "-  " + d, true));
            }

            foreach (var d in plan.AddedDirs)
            {
                sections.Add(new ConfirmDialog.Section("", "+  " + d, true));
            }
        }

        sections.Add(new ConfirmDialog.Section("", UiResources.T("vrHintRestart"), false));
        if (group.ManagerWarning is not null)
        {
            sections.Add(new ConfirmDialog.Section("", group.ManagerWarning, false));
        }

        if (toSystem)
        {
            // 系统级切换:管理员写入标识 + 全用户生效说明(7.1-4 / 7.5 优先级要求)
            sections.Add(new ConfirmDialog.Section("", UiResources.T("vrHintSystemScope"), false));
        }
        else
        {
            var sysRes = CommandResolver.Resolve(
                spec.ExeName, PathParser.Split(snap.SystemPath?.RawValue), [], snap.Ctx.LookupVar, SafeFileExists);
            if (sysRes.Winner is not null
                && PathParser.NormalizeForCompare(sysRes.Winner.Directory) != PathParser.NormalizeForCompare(spec.BinDir(row.V.Root)))
            {
                sections.Add(new ConfirmDialog.Section("", UiResources.T("vrHintSystemShadow"), false));
            }
        }

        foreach (var warn in CollectSwitchWarnings(spec, row.V.Root, snap))
        {
            sections.Add(new ConfirmDialog.Section("", warn, false));
        }

        var scopeLabel = UiResources.T(toSystem ? "vrScopeSystem" : "vrScopeUser");
        if (!ConfirmDialog.Show(null,
                string.Format(UiResources.T("vrSwitchTitle"), spec.Name, row.Label) + " · " + scopeLabel,
                UiResources.T("vrSwitchConfirm"), false, sections.ToArray()))
        {
            return;
        }

        try
        {
            _runner.Execute(string.Format(UiResources.T("vrTxSwitch"), spec.Name, row.Label), plan.ToChanges());
            Log.Information("已切换 {Tool} → {Root}(作用域={Scope})", spec.Name, row.V.Root, scope);
            await ScanAsync();
        }
        catch (EnvConflictException)
        {
            SetWarning(UiResources.T("ptConflict"));
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("vrSwitchFailed")}: {EnvErrorText.For(ex)}");
            Log.Error(ex, "版本切换失败:{Tool} → {Root}", spec.Name, row.V.Root);
        }
    }

    /// <summary>7.5/7.6 细则:旧变量(JDK_HOME/JRE_HOME/CLASSPATH/M2_HOME)仍指向别处时只警告,不修改。</summary>
    private static List<string> CollectSwitchWarnings(ToolSpec spec, string targetRoot, ToolEnvSnapshot snap)
    {
        var warnings = new List<string>();
        var targetNorm = PathParser.NormalizeForCompare(targetRoot);

        void CheckLegacyVar(string name, bool substringMatch)
        {
            var value = snap.Ctx.LookupVar(name);
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            var pointsElsewhere = substringMatch
                ? value.Contains("jdk", StringComparison.OrdinalIgnoreCase)
                  && !PathParser.NormalizeForCompare(value.Trim().Trim('"')).Contains(targetNorm, StringComparison.OrdinalIgnoreCase)
                : PathParser.NormalizeForCompare(value.Trim().Trim('"').TrimEnd('\\')) != targetNorm;
            if (pointsElsewhere)
            {
                warnings.Add(string.Format(UiResources.T("vrWarnLegacyVar"), name, value));
            }
        }

        if (spec.Key == "java")
        {
            CheckLegacyVar("JDK_HOME", substringMatch: false);
            CheckLegacyVar("JRE_HOME", substringMatch: false);
            CheckLegacyVar("CLASSPATH", substringMatch: true);
        }
        else if (spec.Key == "maven")
        {
            CheckLegacyVar("M2_HOME", substringMatch: false);
        }

        return warnings;
    }

    private void SetWarning(string message)
    {
        Warning = message;
        OnPropertyChanged(nameof(HasWarning));
    }

    // ---------- 第 18 步:官方版本下载与安装 ----------

    /// <summary>当前设置反推各工具的下载源选择:0=官方,1=国内镜像。</summary>
    internal static int MirrorIndexOf(string toolKey)
    {
        var s = SettingsStore.Load();
        return toolKey switch
        {
            "node" => string.IsNullOrWhiteSpace(s.NodeMirrorBase) ? 0 : 1,
            "maven" => string.IsNullOrWhiteSpace(s.MavenMirrorBase) ? 0 : 1,
            "java" => s.JavaCnMirror ? 1 : 0,
            "go" or "gradle" or "python" => s.CnMirrorTools.Contains(toolKey) ? 1 : 0,
            _ => 0,
        };
    }

    private async Task UninstallAsync(ToolGroupCard group, VersionRow row)
    {
        var snap = _snap;
        if (snap is null || _uninstallBusy)
        {
            return;
        }

        if (!_user.Success || _user.Sid is null)
        {
            SetWarning(UiResources.T("vrNoUser"));
            return;
        }

        var spec = group.Spec;
        var root = row.V.Root;
        var rootNorm = PathParser.NormalizeForCompare(root);

        // 占用该目录的运行中进程(如 java.exe/nginx.exe)——卸载时强制结束
        var blockers = await Task.Run(() => ToolUninstaller.FindProcessesUsing(root));

        // 其它已装版本(列表按版本降序);有则卸载后自动切换过去,没有则直接清环境变量
        var others = group.Versions
            .Where(r => !ReferenceEquals(r, row) && PathParser.NormalizeForCompare(r.Root) != rootNorm)
            .ToList();

        IReadOnlyList<EnvChange> changes;
        string txTitle;
        string? hint = null;
        if (others.Count > 0)
        {
            var target = others[0];
            var toSystem = !string.IsNullOrWhiteSpace(snap.SystemVar(spec.HomeVar));
            var scope = toSystem ? EnvVarScope.System : EnvVarScope.User;
            var pathEntry = toSystem ? snap.SystemPath : snap.UserPath;
            var homeOld = toSystem ? snap.SystemVar(spec.HomeVar) : snap.UserVar(spec.HomeVar);
            var plan = SwitchPlanner.Plan(
                spec, target.Root,
                group.Versions.Select(r => r.V.Root).ToList(),
                PathParser.Split(pathEntry?.RawValue),
                pathEntry?.Kind ?? EnvVarKind.ExpandString,
                pathEntry?.RawValue,
                homeOld,
                snap.Ctx.LookupVar, scope);
            changes = plan?.ToChanges() ?? [];
            txTitle = string.Format(UiResources.T("unTxSwitch"), spec.Name, row.Label, target.Label);
            if (row.IsEffective || row.IsHomeCurrent)
            {
                hint = string.Format(UiResources.T("unSwitchHint"), spec.Name, target.Label);
            }
        }
        else
        {
            changes = BuildDropEnvChanges(spec, root, snap);
            txTitle = string.Format(UiResources.T("unTxUninstall"), spec.Name, row.Label);
            if (row.IsEffective || row.IsHomeCurrent)
            {
                hint = string.Format(UiResources.T("unDropHint"), spec.HomeVar);
            }
        }

        var sections = new List<ConfirmDialog.Section>();
        if (hint is not null)
        {
            sections.Add(new ConfirmDialog.Section("", hint, false));
        }

        if (blockers.Count > 0)
        {
            sections.Add(new ConfirmDialog.Section(UiResources.T("unLblBusy"),
                string.Join("\n", blockers.Select(b => $"{b.Name} (PID {b.Id})")), true));
            sections.Add(new ConfirmDialog.Section("", UiResources.T("unKillHint"), false));
        }

        sections.Add(new ConfirmDialog.Section(UiResources.T("unLblDir"), root, true));
        sections.AddRange(EnvPreviewSections(changes));

        var packages = _uninstaller.PackageFiles(_uninstaller.FindEntry(root));
        if (packages.Count > 0)
        {
            sections.Add(new ConfirmDialog.Section(UiResources.T("unLblPackages"),
                string.Join("\n", packages), true));
        }

        var cacheDirs = ToolUninstaller.DefaultCacheDirs(spec.Key, snap.Ctx.LookupVar)
            .Where(Directory.Exists)
            .ToList();
        ConfirmDialog.Section? cacheCheck = null;
        if (cacheDirs.Count > 0)
        {
            sections.Add(new ConfirmDialog.Section(UiResources.T("unLblCache"),
                string.Join("\n", cacheDirs), true));
            cacheCheck = new ConfirmDialog.Section("", UiResources.T("unCheckCache"), false) { IsCheck = true };
            sections.Add(cacheCheck);
        }

        sections.Add(new ConfirmDialog.Section("", UiResources.T("vrHintRestart"), false));

        if (!ConfirmDialog.Show(null,
                string.Format(UiResources.T("unTitle"), spec.Name, row.Label),
                UiResources.T("unOk"), true, sections.ToArray()))
        {
            return;
        }

        _uninstallBusy = true;
        try
        {
            // 先强杀占用进程再动文件,否则 Windows 文件锁会让目录删不掉
            if (blockers.Count > 0)
            {
                await Task.Run(() => ToolUninstaller.KillProcesses(blockers));
            }

            // 先落环境事务(历史页可撤销),再删文件,避免 PATH 悬空指向已删目录
            if (changes.Count > 0)
            {
                _runner.Execute(txTitle, changes);
            }

            var silentCmd = UninstallCommandLookup.Find(root);
            var report = await Task.Run(() => _uninstaller.Uninstall(
                spec, root, cacheCheck?.Checked == true, snap.Ctx.LookupVar, silentCmd));
            SetWarning(string.Format(UiResources.T("unDone"), spec.Name, row.Label,
                FormatBytes(report.FreedBytes)));
            Log.Information("已卸载 {Tool}:{Root},释放 {Freed} 字节,清安装包 {Pkgs} 个,清缓存 {Caches} 个",
                spec.Name, root, report.FreedBytes, report.RemovedPackages.Count, report.RemovedCaches.Count);
            await ScanAsync();
        }
        catch (EnvConflictException)
        {
            SetWarning(UiResources.T("ptConflict"));
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("unFailed")}: {EnvErrorText.For(ex)}");
            Log.Error(ex, "卸载失败:{Tool} {Root}", spec.Name, root);
        }
        finally
        {
            _uninstallBusy = false;
        }
    }

    /// <summary>卸载最后一个版本的环境变更:两个作用域 PATH 摘掉该工具的 bin 目录,指向该目录的 HOME 变量删除。</summary>
    private static List<EnvChange> BuildDropEnvChanges(ToolSpec spec, string root, ToolEnvSnapshot snap)
    {
        var changes = new List<EnvChange>();
        var binNorm = PathParser.NormalizeForCompare(spec.BinDir(root));
        var rootNorm = PathParser.NormalizeForCompare(root);

        foreach (var (scope, pathEntry) in new[]
                 { (EnvVarScope.System, snap.SystemPath), (EnvVarScope.User, snap.UserPath) })
        {
            if (pathEntry is null)
            {
                continue;
            }

            var parts = PathParser.Split(pathEntry.RawValue);
            var keep = parts.Where(e => !ExpandsToBin(e, binNorm, snap.Ctx.LookupVar)).ToList();
            if (keep.Count == parts.Count)
            {
                continue;
            }

            changes.Add(new EnvChange
            {
                Scope = scope,
                Name = "Path",
                Old = new EnvVarSnapshot(pathEntry.Kind, pathEntry.RawValue),
                New = new EnvVarSnapshot(pathEntry.Kind, PathParser.Join(keep)),
            });
        }

        foreach (var (scope, entries) in new[]
                 { (EnvVarScope.System, snap.SystemEntries), (EnvVarScope.User, snap.UserEntries) })
        {
            var e = entries.FirstOrDefault(x =>
                x.Name.Equals(spec.HomeVar, StringComparison.OrdinalIgnoreCase));
            if (e is null)
            {
                continue;
            }

            var exp = PathParser.Expand(e.RawValue, snap.Ctx.LookupVar);
            var value = exp.FullyExpanded
                ? exp.Value
                : e.RawValue.Trim().Trim('"').TrimEnd('\\');
            if (PathParser.NormalizeForCompare(value) != rootNorm)
            {
                continue;
            }

            changes.Add(new EnvChange
            {
                Scope = scope,
                Name = spec.HomeVar,
                Old = new EnvVarSnapshot(e.Kind, e.RawValue),
                New = null,
            });
        }

        return changes;
    }

    private static bool ExpandsToBin(string entry, string binNorm, Func<string, string?> lookup)
    {
        var exp = PathParser.Expand(entry, lookup);
        return exp.FullyExpanded && PathParser.NormalizeForCompare(exp.Value) == binNorm;
    }

    /// <summary>确认对话框里的环境变更预览:PATH 被移除的条目 + HOME 旧值→新值/(删除)。</summary>
    private static List<ConfirmDialog.Section> EnvPreviewSections(IReadOnlyList<EnvChange> changes)
    {
        var list = new List<ConfirmDialog.Section>();
        foreach (var c in changes)
        {
            if (c.Name.Equals("Path", StringComparison.OrdinalIgnoreCase))
            {
                var newSet = new HashSet<string>(PathParser.Split(c.New?.Value), StringComparer.Ordinal);
                foreach (var e in PathParser.Split(c.Old?.Value).Where(e => !newSet.Contains(e)))
                {
                    list.Add(new ConfirmDialog.Section("", "-  " + e, true));
                }
            }
            else
            {
                var nv = c.New is null ? UiResources.T("unVarDeleted") : c.New.Value;
                list.Add(new ConfirmDialog.Section(
                    string.Format(UiResources.T("unLblVar"), c.Name),
                    $"{c.Old?.Value ?? "—"} → {nv}", true));
            }
        }

        return list;
    }

    internal static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:F1} GB",
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:F0} MB",
        >= 1024 => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B",
    };

    private static bool SafeFileExists(string path)
    {
        try
        {
            var t = Task.Run(() => File.Exists(path));
            return t.Wait(1000) && t.Result;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>一个工具的版本组(Java/Maven/Node/Git/MySQL/FFmpeg)。</summary>
public sealed partial class ToolGroupCard : ObservableObject
{
    public ToolGroupCard(ToolSpec spec) => Spec = spec;

    public ToolSpec Spec { get; }
    public ObservableCollection<VersionRow> Versions { get; } = [];
    public string Title => Spec.Name;
    public string HomeText { get; init; } = "";
    public bool HasHome => HomeText.Length > 0;
    public string? ManagerWarning { get; set; }

    public Func<Task>? AddRequested { get; set; }
    public Func<VersionRow, Task>? SwitchRequested { get; set; }
    public Func<Task>? DownloadNewRequested { get; set; }
    public Func<ToolGroupCard, VersionRow, Task>? UninstallRequested { get; set; }

    [RelayCommand]
    private Task Add() => AddRequested?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Switch(VersionRow? row) =>
        row is null ? Task.CompletedTask : SwitchRequested?.Invoke(row) ?? Task.CompletedTask;

    [RelayCommand]
    private Task DownloadNew() => DownloadNewRequested?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Uninstall(VersionRow? row) =>
        row is null || UninstallRequested is null
            ? Task.CompletedTask
            : UninstallRequested.Invoke(this, row);
}

/// <summary>组内一个已装版本行。</summary>
public sealed class VersionRow
{
    public VersionRow(InstalledVersion version, bool isEffective, bool isHomeCurrent, bool isManaged, bool canUninstall)
    {
        V = version;
        IsEffective = isEffective;
        IsHomeCurrent = isHomeCurrent;
        IsManaged = isManaged;
        CanUninstall = canUninstall;
    }

    public InstalledVersion V { get; }
    public string Root => V.Root;
    public string Label => string.IsNullOrEmpty(V.Version) ? Path.GetFileName(V.Root) : V.Version!;
    public bool IsEffective { get; }
    public bool IsHomeCurrent { get; }
    public bool IsManaged { get; }
    /// <summary>由本工具安装(受管目录或清单登记),允许卸载。</summary>
    public bool CanUninstall { get; }
    public bool ShowHomeBadge => IsHomeCurrent && !IsEffective;
    public bool CanSwitch => !IsEffective;
}
