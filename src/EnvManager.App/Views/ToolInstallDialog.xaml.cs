using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using EnvManager.App.Services;
using EnvManager.App.ViewModels;
using EnvManager.Core.Environment;
using EnvManager.Core.Install;
using EnvManager.Core.Settings;
using EnvManager.Core.Tools;
using EnvManager.Windows;
using Serilog;

namespace EnvManager.App.Views;

/// <summary>环境检测页的页内"下载安装"对话框:选版本 + 选下载源 → 下载/校验/解压安装 →
/// 自动写 HOME 与用户 PATH(可撤销事务)。安装包保留在用户选定的下载目录。</summary>
public partial class ToolInstallDialog : Window
{
    private static readonly HttpClient Http = CreateHttp();
    private static bool _aclApplied;

    private readonly ToolSpec _spec;
    private readonly InteractiveUserResult _user;
    private readonly IEnvironmentRepository _repository;
    private readonly EnvTransactionRunner _runner;
    private readonly ToolInstaller _installer;
    private readonly ObservableCollection<ReleaseItem> _items = [];
    private readonly List<ReleaseItem> _all = [];
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _mirrorInit;
    private bool _seriesInit;

    /// <summary>安装成功后的提示语(含 PATH 写入失败的场景),供检测页展示。</summary>
    public string? ResultNote { get; private set; }

    public ToolInstallDialog(
        ToolSpec spec,
        InteractiveUserResult user,
        IEnvironmentRepository repository,
        EnvTransactionRunner runner)
    {
        InitializeComponent();
        _spec = spec;
        _user = user;
        _repository = repository;
        _runner = runner;
        var commonData = System.Environment.GetFolderPath(
            System.Environment.SpecialFolder.CommonApplicationData);
        _installer = new ToolInstaller(
            Http,
            ManagedPaths.ToolsRoot,
            VersionsViewModel.DefaultDownloadFolder(commonData),
            ManagedPaths.LegacyToolsRoot);

        Title = string.Format(UiResources.T("diTitle"), spec.Name);
        TitleText.Text = Title;
        DescText.Text = string.Format(UiResources.T("diDesc"), spec.Name, spec.HomeVar);
        VersionLabel.Text = UiResources.T("diVersionLabel");
        MirrorLabel.Text = UiResources.T("vrMirrorLabel");
        InstallButton.Content = UiResources.T("diInstallBtn");

        VersionList.ItemsSource = _items;
        MirrorBox.ItemsSource = new[] { UiResources.T("vrMirrorOfficial"), UiResources.T("vrMirrorCn") };
        _mirrorInit = true;
        MirrorBox.SelectedIndex = VersionsViewModel.MirrorIndexOf(spec.Key);
        _mirrorInit = false;

        if (spec.Key == "git")
        {
            // Git 走官方安装器静默安装,安装器自己写系统 PATH,无需应用再写 HOME/PATH
            ScopeBox.Visibility = Visibility.Collapsed;
        }

        if (spec.Key is "mysql" or "nginx")
        {
            // 官方 CDN/官网无国内镜像,也没有可机读校验文件
            MirrorLabel.Visibility = Visibility.Collapsed;
            MirrorBox.Visibility = Visibility.Collapsed;
            if (spec.Key == "mysql")
            {
                MysqlHintText.Visibility = Visibility.Visible;
            }
        }

        LoadingText.Text = UiResources.T("vrReleasesLoading");
        Loaded += (_, _) => _ = LoadReleasesAsync();
    }

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) EnvManager/0.1");
        return c;
    }

    private async Task LoadReleasesAsync(bool force = false)
    {
        _all.Clear();
        _items.Clear();
        LoadingText.Visibility = Visibility.Visible;
        LoadingText.Text = UiResources.T("vrReleasesLoading");
        try
        {
            // 启动预取的缓存新鲜则秒开;否则等同工具的共享请求(不重复发网络)
            IReadOnlyList<RemoteRelease> list = force
                ? await ReleasePrefetch.GetAsync(_spec.Key, force: true)
                : ReleasePrefetch.TryGetFresh(_spec.Key, out var cached)
                    ? cached
                    : await ReleasePrefetch.GetAsync(_spec.Key);
            foreach (var r in list)
            {
                _all.Add(new ReleaseItem(r, SeriesOf(r.Version)));
            }

            if (_all.Count == 0)
            {
                SeriesBox.ItemsSource = null;
                LoadingText.Text = UiResources.T("vrReleasesEmpty");
            }
            else
            {
                LoadingText.Visibility = Visibility.Collapsed;
                RebuildSeries();
            }
        }
        catch (Exception ex)
        {
            LoadingText.Text = $"{UiResources.T("vrReleasesFailed")}: {ex.Message}";
            Log.Warning(ex, "对话框获取 {Tool} 版本列表失败", _spec.Key);
        }
    }

    /// <summary>版本号 → 大系列:java/node 取主版本(25、8、22),maven/git/mysql 取主次(3.9、2.56、8.4)。</summary>
    private string SeriesOf(string version)
    {
        var i = 0;
        while (i < version.Length && !char.IsDigit(version[i]))
        {
            i++;
        }

        if (i == version.Length)
        {
            // 无数字前缀的版本(ffmpeg master-latest):整体作为一组
            return version;
        }

        var parts = version[i..].Split('.', '+', '-');
        return _spec.Key is "maven" or "git" or "mysql" or "go" or "python" or "nginx" && parts.Length >= 2
            ? parts[0] + "." + parts[1]
            : parts.Length > 0 ? parts[0] : version;
    }

    private string SeriesLabel(string series) =>
        _spec.Key == "java" ? $"Java {series}"
        : _spec.Key == "node" ? $"Node {series}"
        : series;

    /// <summary>重建大版本下拉(降序),保留当前选中系列,然后按系列过滤列表。</summary>
    private void RebuildSeries()
    {
        var prev = (SeriesBox.SelectedItem as SeriesItem)?.Key;
        var series = _all.Select(x => x.Series)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => x, Comparer<string>.Create(ReleaseService.CompareSemverDesc))
            .Select(x => new SeriesItem(x, SeriesLabel(x)))
            .ToList();
        _seriesInit = true;
        SeriesBox.ItemsSource = series;
        SeriesBox.SelectedItem = series.FirstOrDefault(s => s.Key == prev) ?? series.FirstOrDefault();
        _seriesInit = false;
        ApplySeriesFilter();
    }

    private void OnSeriesChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_seriesInit)
        {
            return;
        }

        ApplySeriesFilter();
    }

    private void ApplySeriesFilter()
    {
        var sel = (SeriesBox.SelectedItem as SeriesItem)?.Key;
        _items.Clear();
        foreach (var it in _all.Where(x => x.Series == sel))
        {
            _items.Add(it);
        }

        if (_items.Count > 0)
        {
            VersionList.SelectedIndex = 0;
        }
    }

    private sealed record SeriesItem(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private void OnMirrorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_mirrorInit || _busy)
        {
            return;
        }

        var idx = MirrorBox.SelectedIndex;
        if (idx < 0)
        {
            return;
        }

        try
        {
            var s = SettingsStore.Load();
            switch (_spec.Key)
            {
                case "node":
                    s.NodeMirrorBase = idx == 1 ? DownloadSources.NodeCnBase : null;
                    break;
                case "maven":
                    s.MavenMirrorBase = idx == 1 ? DownloadSources.MavenCnBase : null;
                    break;
                case "java":
                    s.JavaCnMirror = idx == 1;
                    break;
                case "go" or "gradle" or "python":
                    if (idx == 1)
                    {
                        if (!s.CnMirrorTools.Contains(_spec.Key))
                        {
                            s.CnMirrorTools.Add(_spec.Key);
                        }
                    }
                    else
                    {
                        s.CnMirrorTools.Remove(_spec.Key);
                    }

                    break;
            }

            SettingsStore.Save(s);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "保存下载源选择失败");
        }

        // 换源改变列表里的下载地址,绕过缓存强制重取
        _ = LoadReleasesAsync(force: true);
    }

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var item = VersionList.SelectedItem as ReleaseItem;
        if (item is null)
        {
            SetStatus(UiResources.T("diPickVersion"));
            return;
        }

        if (!_user.Success || _user.Sid is null)
        {
            SetStatus(UiResources.T("vrNoUser"));
            return;
        }

        // 保存目录:首次询问一次并记住,后续直接复用
        var saveDir = DownloadFolderPicker.PickOnce();
        if (saveDir is null)
        {
            SetStatus(UiResources.T("vrCancelled"));
            return;
        }

        var cts = new CancellationTokenSource();
        _cts = cts;
        var task = DownloadHub.Track($"{_spec.Name} {item.R.Version}",
            item.R.FileName, saveDir, cts.Cancel);
        SetBusy(true);
        StatusText.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        Bar.IsIndeterminate = true;
        Bar.Value = 0;
        ProgressText.Text = UiResources.T("vrStagePreparing");
        void Fail(string msg)
        {
            SetStatus(msg);
            DownloadHub.Fail(task, msg);
        }

        var installed = false;
        try
        {
            // git/ffmpeg 选"国内镜像"= GitHub 加速代理(仅换传输地址,哈希仍按官方 digest 校验)
            var release = item.R;
            if (_spec.Key is "git" or "ffmpeg" && MirrorBox.SelectedIndex == 1
                && release.Url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            {
                release = release with { Url = DownloadSources.GhProxyPrefix + release.Url };
            }

            var progress = new Progress<InstallProgress>(p =>
            {
                ApplyProgress(p);
                DownloadHub.ApplyInstallProgress(task, p);
            });
            var entry = await _installer.InstallAsync(release, _spec, progress, cts.Token, saveDir);
            if (!_aclApplied)
            {
                _aclApplied = true;
                var aclErr = ToolDirectoryAcl.TryApply(_installer.ToolsRoot);
                if (aclErr is not null)
                {
                    Log.Warning("受管工具目录 ACL 设置失败:{Error}", aclErr);
                }
            }

            Log.Information("页内安装完成:{Tool} {Version}:{Root}", _spec.Key, entry.Version, entry.Root);
            InstalledVersion = entry.Version;

            if (_spec.Key == "git")
            {
                ResultNote = string.Format(UiResources.T("diGitDone"), _spec.Name, entry.Version);
            }
            else
            {
                // 装完自动写 HOME + PATH(默认系统级,可撤销事务)
                try
                {
                    await ApplyEnvAsync(entry.Root);
                    ResultNote = string.Format(UiResources.T("diDone"), _spec.Name, entry.Version);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "页内安装后写入 PATH 失败:{Root}", entry.Root);
                    ResultNote = string.Format(UiResources.T("diPathWriteFailed"), _spec.Name, EnvErrorText.For(ex));
                }
            }

            DownloadHub.Complete(task);
            installed = true;
            // 用户可能已点 X 关掉对话框(下载在后台继续):窗口已关时不能再设 DialogResult,
            // 否则 WPF 抛异常会把已成功的安装误标为失败
            if (IsLoaded)
            {
                DialogResult = true;
                Close();
            }
        }
        catch (OperationCanceledException)
        {
            Fail(cts.IsCancellationRequested
                ? UiResources.T("vrCancelled")
                : $"{UiResources.T("vrNetFail")}: timeout/cancel");
            DownloadHub.Cancelled(task);
        }
        catch (TargetExistsException)
        {
            Fail(UiResources.T("vrTargetExists"));
        }
        catch (HashMismatchException ex)
        {
            Fail($"{UiResources.T("vrHashMismatch")}. {ex.Message}");
        }
        catch (DiskSpaceException ex)
        {
            Fail($"{UiResources.T("vrDiskFull")}. {ex.Message}");
        }
        catch (PackageStructureException ex)
        {
            Fail($"{UiResources.T("vrBadPackage")}. {ex.Message}");
        }
        catch (ChecksumMissingException ex)
        {
            Fail($"{UiResources.T("vrChecksumMissing")}. {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            Fail($"{UiResources.T("vrNetFail")}: {ex.Message}");
        }
        catch (Exception ex)
        {
            if (installed)
            {
                Log.Warning(ex, "安装完成后的收尾异常(窗口可能已被用户关闭)");
            }
            else
            {
                Fail($"{UiResources.T("vrInstallFailed")}: {ex.Message}");
                Log.Error(ex, "页内安装 {Tool} {Version} 失败", _spec.Key, item.Version);
            }
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            ProgressPanel.Visibility = Visibility.Collapsed;
        }
    }

    private async Task ApplyEnvAsync(string root)
    {
        var snap = await ToolContextFactory.CreateAsync(_user, _repository);
        var roots = (await Task.Run(() => VersionScanner.Scan(_spec, snap.Ctx)))
            .Select(v => v.Root).ToList();
        if (!roots.Any(r => PathParser.NormalizeForCompare(r) == PathParser.NormalizeForCompare(root)))
        {
            roots.Add(root);
        }

        var toSystem = ScopeBox.IsChecked == true;
        var pathEntry = toSystem ? snap.SystemPath : snap.UserPath;
        var homeOld = toSystem ? snap.SystemVar(_spec.HomeVar) : snap.UserVar(_spec.HomeVar);
        var plan = SwitchPlanner.Plan(
            _spec, root, roots,
            PathParser.Split(pathEntry?.RawValue),
            pathEntry?.Kind ?? EnvVarKind.ExpandString,
            pathEntry?.RawValue,
            homeOld,
            snap.Ctx.LookupVar,
            toSystem ? EnvVarScope.System : EnvVarScope.User);
        if (plan is null)
        {
            return;
        }

        _runner.Execute(
            string.Format(UiResources.T("diTxInstall"), _spec.Name, InstalledVersion ?? ""),
            plan.ToChanges());
        Log.Information("已把 {Tool} 写入 {Scope} HOME/PATH:{Root}",
            _spec.Key, toSystem ? "系统级" : "用户级", root);
    }

    /// <summary>安装成功但环境变量写入可能失败时也返回 true,提示语见 ResultNote。</summary>
    public string? InstalledVersion { get; private set; }

    private void ApplyProgress(InstallProgress p)
    {
        switch (p.Stage)
        {
            case InstallStage.Downloading:
                Bar.IsIndeterminate = false;
                if (p.BytesTotal is > 0 and var total)
                {
                    Bar.Value = p.BytesDone * 100.0 / total;
                    var text = $"{VersionsViewModel.FormatBytes(p.BytesDone)} / {VersionsViewModel.FormatBytes(total)}";
                    if (p.SpeedBps is > 0 and var speed)
                    {
                        text += " · " + VersionsViewModel.FormatBytes((long)speed) + "/s";
                    }

                    ProgressText.Text = text;
                }
                else
                {
                    ProgressText.Text = VersionsViewModel.FormatBytes(p.BytesDone);
                }

                break;
            case InstallStage.Verifying:
                Bar.IsIndeterminate = false;
                Bar.Value = 100;
                ProgressText.Text = UiResources.T("vrStageVerifying");
                break;
            case InstallStage.Extracting:
                ProgressText.Text = UiResources.T("vrStageExtracting");
                break;
            case InstallStage.Finalizing:
                ProgressText.Text = UiResources.T("vrStageFinalizing");
                break;
        }
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        InstallButton.IsEnabled = !value;
        MirrorBox.IsEnabled = !value;
        SeriesBox.IsEnabled = !value;
        VersionList.IsEnabled = !value;
        ScopeBox.IsEnabled = !value;
        CancelButton.Content = value ? UiResources.T("vrCancel") : UiResources.T("vbCancel");
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            _cts?.Cancel();
            CancelButton.IsEnabled = false;
            return;
        }

        Close();
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }

    /// <summary>对话框版本行。</summary>
    private sealed class ReleaseItem
    {
        public ReleaseItem(RemoteRelease release, string series)
        {
            R = release;
            Series = series;
        }

        public RemoteRelease R { get; }
        public string Series { get; }
        public string Version => R.Version;
        public string VersionText => R.Version;
        public string InfoText => R.SizeBytes is > 0 and var size
            ? $"{VersionsViewModel.FormatBytes(size)} · {R.SourceHost}"
            : R.SourceHost;
    }
}
