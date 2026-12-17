using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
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

    private readonly InteractiveUserResult _user;
    private readonly IEnvironmentRepository _repository;
    private readonly EnvTransactionRunner _runner;
    private ToolEnvSnapshot? _snap;
    private readonly Dictionary<string, List<InstalledVersion>> _cache = new();
    private readonly Dictionary<string, List<RemoteRelease>> _releaseCache = new();
    private readonly Dictionary<string, bool> _scopeSel = new();
    private readonly ReleaseService _releases = new(Http);
    private readonly ToolInstaller _installer;
    private CancellationTokenSource? _downloadCts;
    private string? _downloadKey;
    private bool _aclApplied;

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
            foreach (var spec in ToolCatalog.Switchable)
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
        foreach (var spec in ToolCatalog.Switchable)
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
                group.Versions.Add(new VersionRow(v, winnerDir == binNorm, isHome,
                    _installer.IsManagedRoot(v.Root)));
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
            group.SystemScope = _scopeSel.GetValueOrDefault(spec.Key);
            group.MirrorLabels = [UiResources.T("vrMirrorOfficial"), UiResources.T("vrMirrorCn")];
            group.MirrorIndex = MirrorIndexOf(spec.Key);
            group.MirrorChanged = (g, idx) => OnMirrorChanged(g, idx);
            group.PropertyChanged += (_, ev) =>
            {
                if (ev.PropertyName == nameof(ToolGroupCard.SystemScope))
                {
                    _scopeSel[spec.Key] = group.SystemScope;
                }
            };
            group.LoadReleasesRequested = () => LoadReleasesAsync(group);
            group.DownloadRequested = (g, row) => DownloadAsync(g, row);
            group.CancelRequested = CancelDownload;
            group.RemoveRequested = (g, row) => RemoveManagedAsync(g, row);
            group.OpenDownloadsRequested = OpenDownloads;
            AttachReleases(group);
            if (_downloadKey == spec.Key && _downloadCts is not null)
            {
                group.Downloading = true;
            }

            Groups.Add(group);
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
        var input = InputDialog.Show(null, UiResources.T("vrAddTitle"),
            string.Format(UiResources.T("vrAddPrompt"), spec.ExeRelPath), UiResources.T("vrAddOk"));
        if (input is null)
        {
            return;
        }

        var root = input.Trim().Trim('"').TrimEnd('\\');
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
            _installer.IsManagedRoot(root)));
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
        var toSystem = group.SystemScope;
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
            _ => 0,
        };
    }

    private void OnMirrorChanged(ToolGroupCard group, int index)
    {
        try
        {
            var s = SettingsStore.Load();
            switch (group.Spec.Key)
            {
                case "node":
                    s.NodeMirrorBase = index == 1 ? DownloadSources.NodeCnBase : null;
                    break;
                case "maven":
                    s.MavenMirrorBase = index == 1 ? DownloadSources.MavenCnBase : null;
                    break;
                case "java":
                    s.JavaCnMirror = index == 1;
                    break;
            }

            SettingsStore.Save(s);
            _releaseCache.Remove(group.Spec.Key);
            group.Releases.Clear();
            _ = LoadReleasesAsync(group);
            Log.Information("{Tool} 下载源切换为{Src}", group.Spec.Key, index == 1 ? "国内镜像" : "官方");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "保存下载源选择失败");
        }
    }

    private async Task LoadReleasesAsync(ToolGroupCard group)
    {
        if (group.ReleasesLoading)
        {
            return;
        }

        group.ReleasesLoading = true;
        group.ReleasesError = null;
        try
        {
            var settings = SettingsStore.Load();
            var list = await _releases.GetReleasesAsync(
                group.Spec.Key, settings.NodeMirrorBase, settings.MavenMirrorBase,
                CancellationToken.None, settings.JavaCnMirror);
            _releaseCache[group.Spec.Key] = [.. list];
            if (list.Count == 0)
            {
                group.ReleasesError = UiResources.T("vrReleasesEmpty");
            }
        }
        catch (Exception ex)
        {
            group.ReleasesError = $"{UiResources.T("vrReleasesFailed")}: {ex.Message}";
            Log.Warning(ex, "获取 {Tool} 可下载版本列表失败", group.Spec.Key);
        }

        group.ReleasesLoading = false;
        AttachReleases(group);
    }

    /// <summary>把缓存的可下载版本挂到卡片上,并标记已安装项;语言切换重建卡片后也要调用。</summary>
    private void AttachReleases(ToolGroupCard group)
    {
        group.Releases.Clear();
        foreach (var r in _releaseCache.GetValueOrDefault(group.Spec.Key) ?? [])
        {
            var dir = Path.Combine(_installer.ToolsRoot, group.Spec.Key, ToolInstaller.Sanitize(r.Version));
            var installed = group.Versions.Any(v =>
                PathParser.NormalizeForCompare(v.Root) == PathParser.NormalizeForCompare(dir));
            group.Releases.Add(new ReleaseRow(r, installed));
        }
    }

    private async Task DownloadAsync(ToolGroupCard group, ReleaseRow row)
    {
        if (_downloadCts is not null)
        {
            SetWarning(UiResources.T("vrDownloadBusy"));
            return;
        }

        if (row.IsInstalled)
        {
            SetWarning(UiResources.T("vrAlreadyInstalled"));
            return;
        }

        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        _downloadKey = group.Spec.Key;
        group.Downloading = true;
        group.Percent = 0;
        group.ProgressText = UiResources.T("vrStagePreparing");
        try
        {
            // 用户自选安装包保存位置(默认上次的目录 / 系统"下载"文件夹);取消则中止
            var saveDir = PickSaveFolder();
            if (saveDir is null)
            {
                SetWarning(UiResources.T("vrCancelled"));
                return;
            }

            var progress = new Progress<InstallProgress>(p => ApplyProgress(group, p));
            var entry = await _installer.InstallAsync(row.R, group.Spec, progress, cts.Token, saveDir);
            if (!_aclApplied)
            {
                _aclApplied = true;
                var aclErr = ToolDirectoryAcl.TryApply(_installer.ToolsRoot);
                if (aclErr is not null)
                {
                    Log.Warning("受管工具目录 ACL 设置失败:{Error}", aclErr);
                }
            }

            Log.Information("已安装受管 {Tool} {Version}:{Root}", entry.ToolKey, entry.Version, entry.Root);
            SetWarning(string.Format(UiResources.T("vrInstalled"), entry.Version));
            await ScanAsync();
        }
        catch (OperationCanceledException)
        {
            SetWarning(cts.IsCancellationRequested
                ? UiResources.T("vrCancelled")
                : $"{UiResources.T("vrNetFail")}: timeout/cancel");
        }
        catch (TargetExistsException)
        {
            SetWarning(UiResources.T("vrTargetExists"));
        }
        catch (HashMismatchException ex)
        {
            SetWarning($"{UiResources.T("vrHashMismatch")}. {ex.Message}");
        }
        catch (DiskSpaceException ex)
        {
            SetWarning($"{UiResources.T("vrDiskFull")}. {ex.Message}");
        }
        catch (PackageStructureException ex)
        {
            SetWarning($"{UiResources.T("vrBadPackage")}. {ex.Message}");
        }
        catch (ChecksumMissingException ex)
        {
            SetWarning($"{UiResources.T("vrChecksumMissing")}. {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            SetWarning($"{UiResources.T("vrNetFail")}: {ex.Message}");
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("vrInstallFailed")}: {ex.Message}");
            Log.Error(ex, "安装 {Tool} {Version} 失败", group.Spec.Key, row.Version);
        }
        finally
        {
            _downloadCts.Dispose();
            _downloadCts = null;
            _downloadKey = null;
            group.Downloading = false;
            group.Percent = 0;
            group.ProgressText = "";
        }
    }

    /// <summary>保存目录:首次弹一次选择框并记住,之后所有下载直接复用;返回 null 表示用户取消。</summary>
    private static string? PickSaveFolder() => DownloadFolderPicker.PickOnce();

    /// <summary>进度回调(Progress&lt;T&gt; 已投递回 UI 线程);语言切换重建卡片后按 key 找当前卡片。</summary>
    private void ApplyProgress(ToolGroupCard group, InstallProgress p)
    {
        var card = Groups.FirstOrDefault(g => g.Spec.Key == group.Spec.Key) ?? group;
        switch (p.Stage)
        {
            case InstallStage.Downloading:
            {
                if (p.BytesTotal is > 0 and var total)
                {
                    card.Percent = (int)(p.BytesDone * 100 / total);
                    card.ProgressText = $"{FormatBytes(p.BytesDone)} / {FormatBytes(total)}";
                }
                else
                {
                    card.ProgressText = FormatBytes(p.BytesDone);
                }

                if (p.SpeedBps is > 0 and var speed)
                {
                    card.ProgressText += " · " + FormatSpeed(speed);
                }

                break;
            }
            case InstallStage.Verifying:
                card.Percent = 100;
                card.ProgressText = UiResources.T("vrStageVerifying");
                break;
            case InstallStage.Extracting:
                card.ProgressText = UiResources.T("vrStageExtracting");
                break;
            case InstallStage.Finalizing:
                card.ProgressText = UiResources.T("vrStageFinalizing");
                break;
        }
    }

    private void CancelDownload(ToolGroupCard group)
    {
        if (_downloadKey == group.Spec.Key)
        {
            _downloadCts?.Cancel();
            group.ProgressText = UiResources.T("vrCancelling");
        }
    }

    private void OpenDownloads()
    {
        try
        {
            Directory.CreateDirectory(_installer.DownloadDir);
            Process.Start("explorer.exe", _installer.DownloadDir);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开下载目录失败");
        }
    }

    private async Task RemoveManagedAsync(ToolGroupCard group, VersionRow row)
    {
        if (row.IsEffective)
        {
            SetWarning(UiResources.T("vrRemoveBusy"));
            return;
        }

        if (!ConfirmDialog.Show(null,
                string.Format(UiResources.T("vrRemoveTitle"), group.Spec.Name, row.Label),
                UiResources.T("vrRemoveOk"), true,
                [new ConfirmDialog.Section("", string.Format(UiResources.T("vrRemovePrompt"), row.Root), false)]))
        {
            return;
        }

        try
        {
            await Task.Run(() => _installer.RemoveManaged(row.Root));
            Log.Information("已移除受管版本:{Root}", row.Root);
            await ScanAsync();
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("vrRemoveFailed")}: {ex.Message}");
            Log.Error(ex, "移除受管版本失败:{Root}", row.Root);
        }
    }

    internal static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:F1} GB",
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:F0} MB",
        >= 1024 => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B",
    };

    private static string FormatSpeed(double bytesPerSec) => FormatBytes((long)bytesPerSec) + "/s";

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

/// <summary>一个工具(Java/Maven/Node)的版本组。</summary>
public sealed partial class ToolGroupCard : ObservableObject
{
    public ToolGroupCard(ToolSpec spec) => Spec = spec;

    public ToolSpec Spec { get; }
    public ObservableCollection<VersionRow> Versions { get; } = [];
    public ObservableCollection<ReleaseRow> Releases { get; } = [];
    public string Title => Spec.Name;
    public string HomeText { get; init; } = "";
    public bool HasHome => HomeText.Length > 0;
    public string? ManagerWarning { get; set; }

    [ObservableProperty]
    private bool _releasesLoading;

    [ObservableProperty]
    private string? _releasesError;

    [ObservableProperty]
    private bool _downloading;

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private string _progressText = "";

    /// <summary>切换目标作用域:false=用户级,true=系统级(管理员写入,全用户生效)。</summary>
    [ObservableProperty]
    private bool _systemScope;

    /// <summary>下载源选项(本地化标签,[0]=官方);无可选源时为空,不显示下拉。</summary>
    public IReadOnlyList<string> MirrorLabels { get; set; } = [];

    /// <summary>当前下载源索引;变更即持久化并重载版本列表。</summary>
    [ObservableProperty]
    private int _mirrorIndex;

    partial void OnMirrorIndexChanged(int value) => MirrorChanged?.Invoke(this, value);

    public Action<ToolGroupCard, int>? MirrorChanged { get; set; }

    public Func<Task>? AddRequested { get; set; }
    public Func<VersionRow, Task>? SwitchRequested { get; set; }
    public Func<Task>? LoadReleasesRequested { get; set; }
    public Func<ToolGroupCard, ReleaseRow, Task>? DownloadRequested { get; set; }
    public Action<ToolGroupCard>? CancelRequested { get; set; }
    public Func<ToolGroupCard, VersionRow, Task>? RemoveRequested { get; set; }
    public Action? OpenDownloadsRequested { get; set; }

    [RelayCommand]
    private Task Add() => AddRequested?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Switch(VersionRow? row) =>
        row is null ? Task.CompletedTask : SwitchRequested?.Invoke(row) ?? Task.CompletedTask;

    [RelayCommand]
    private Task LoadReleases() => LoadReleasesRequested?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Download(ReleaseRow? row) =>
        row is null || DownloadRequested is null
            ? Task.CompletedTask
            : DownloadRequested.Invoke(this, row);

    [RelayCommand]
    private void Cancel() => CancelRequested?.Invoke(this);

    [RelayCommand]
    private Task Remove(VersionRow? row) =>
        row is null || RemoveRequested is null
            ? Task.CompletedTask
            : RemoveRequested.Invoke(this, row);

    [RelayCommand]
    private void OpenDownloads() => OpenDownloadsRequested?.Invoke();
}

/// <summary>官方源上的一个可下载版本行。</summary>
public sealed class ReleaseRow(RemoteRelease release, bool isInstalled)
{
    public RemoteRelease R { get; } = release;
    public string Version => R.Version;
    public bool IsInstalled { get; } = isInstalled;
    public string InfoText => R.SizeBytes is > 0 and var size
        ? $"{VersionsViewModel.FormatBytes(size)} · {R.SourceHost}"
        : R.SourceHost;
}

/// <summary>组内一个已装版本行。</summary>
public sealed class VersionRow
{
    public VersionRow(InstalledVersion version, bool isEffective, bool isHomeCurrent, bool isManaged)
    {
        V = version;
        IsEffective = isEffective;
        IsHomeCurrent = isHomeCurrent;
        IsManaged = isManaged;
    }

    public InstalledVersion V { get; }
    public string Root => V.Root;
    public string Label => string.IsNullOrEmpty(V.Version) ? Path.GetFileName(V.Root) : V.Version!;
    public bool IsEffective { get; }
    public bool IsHomeCurrent { get; }
    public bool IsManaged { get; }
    public bool ShowHomeBadge => IsHomeCurrent && !IsEffective;
    public bool CanSwitch => !IsEffective;
}
