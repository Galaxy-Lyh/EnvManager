using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.Core.Environment;
using EnvManager.Core.Tools;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>概览页:变量/Path 统计、Java/Node/Maven 当前版本、最近操作与快捷入口。</summary>
public partial class OverviewViewModel : ObservableObject
{
    private readonly InteractiveUserResult _user;
    private readonly IEnvironmentRepository _repository;
    private readonly EnvTransactionRunner _runner;
    private CancellationTokenSource? _cts;

    [ObservableProperty]
    private int _userVarCount;

    [ObservableProperty]
    private int _sysVarCount;

    [ObservableProperty]
    private int _pathEntryCount;

    [ObservableProperty]
    private int _issueCount;

    [ObservableProperty]
    private string _javaVersion = "…";

    [ObservableProperty]
    private string _nodeVersion = "…";

    [ObservableProperty]
    private string _mavenVersion = "…";

    [ObservableProperty]
    private string _gitVersion = "…";

    [ObservableProperty]
    private string _mySqlVersion = "…";

    [ObservableProperty]
    private string _ffmpegVersion = "…";

    [ObservableProperty]
    private string _goVersion = "…";

    [ObservableProperty]
    private string _pythonVersion = "…";

    [ObservableProperty]
    private string _gradleVersion = "…";

    [ObservableProperty]
    private string _nginxVersion = "…";

    public ObservableCollection<RecentTxItem> Recent { get; } = [];

    public bool HasNoRecent => Recent.Count == 0;

    public OverviewViewModel(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        _user = user;
        _repository = repository;
        _runner = runner;
        UiResources.LanguageChanged += Refresh;
        Refresh();
    }

    [RelayCommand]
    private void Refresh()
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        LoadStats();
        _ = LoadToolsAsync(cts.Token);
    }

    private void LoadStats()
    {
        try
        {
            var sys = _repository.ReadSystemVariables();
            var usr = _user.Success && _user.Sid is not null
                ? _repository.ReadUserVariables(_user.Sid)
                : [];
            SysVarCount = sys.Count;
            UserVarCount = usr.Count;

            var sysPath = sys.FirstOrDefault(e => string.Equals(e.Name, "Path", StringComparison.OrdinalIgnoreCase));
            var usrPath = usr.FirstOrDefault(e => string.Equals(e.Name, "Path", StringComparison.OrdinalIgnoreCase));
            var sysEntries = PathParser.Split(sysPath?.RawValue);
            var usrEntries = PathParser.Split(usrPath?.RawValue);
            PathEntryCount = sysEntries.Count + usrEntries.Count;

            var vars = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in sys) vars[e.Name] = e.RawValue;
            foreach (var e in usr) vars[e.Name] = e.RawValue;
            var lookup = (Func<string, string?>)(name => vars.GetValueOrDefault(name));
            var diags = PathAnalyzer.Analyze(sysEntries, usrEntries, lookup);
            IssueCount = diags.Count(d => d.Issue != PathIssue.Ok);

            Recent.Clear();
            foreach (var tx in _runner.Store.LoadAll().Take(6))
            {
                Recent.Add(new RecentTxItem(
                    tx.Title,
                    tx.Changes.Count,
                    tx.Time.LocalDateTime));
            }

            OnPropertyChanged(nameof(HasNoRecent));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "概览统计读取失败");
        }
    }

    private async Task LoadToolsAsync(CancellationToken token)
    {
        try
        {
            var snap = await ToolContextFactory.CreateAsync(_user, _repository);
            var results = await Task.Run(() => new ToolDetectionService().DetectAll(snap.Ctx), token);
            token.ThrowIfCancellationRequested();
            JavaVersion = VersionText(results, "java");
            NodeVersion = VersionText(results, "node");
            MavenVersion = VersionText(results, "maven");
            GitVersion = VersionText(results, "git");
            MySqlVersion = VersionText(results, "mysql");
            FfmpegVersion = VersionText(results, "ffmpeg");
            GoVersion = VersionText(results, "go");
            PythonVersion = VersionText(results, "python");
            GradleVersion = VersionText(results, "gradle");
            NginxVersion = VersionText(results, "nginx");
        }
        catch (OperationCanceledException)
        {
            // 页面已刷新
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "概览工具版本检测失败");
            JavaVersion = NodeVersion = MavenVersion = "-";
            GitVersion = MySqlVersion = FfmpegVersion = "-";
        }
    }

    private static string VersionText(System.Collections.Generic.IReadOnlyList<ToolInfo> results, string key)
    {
        var info = results.FirstOrDefault(r => r.Key == key);
        if (info is null || info.Status is ToolStatus.NotInstalled)
        {
            return UiResources.T("ovNotInstalled");
        }

        if (info.Version is not null)
        {
            return info.Status == ToolStatus.Installed ? info.Version : $"{info.Version} ({UiResources.T("ovNotOnPath")})";
        }

        return UiResources.T("ovVersionUnknown");
    }

    [RelayCommand]
    private void GoPage(string? key)
    {
        if (key is null)
        {
            return;
        }

        if (System.Windows.Application.Current.MainWindow?.DataContext is MainWindowViewModel shell)
        {
            shell.SelectNav(key);
        }
    }
}

/// <summary>最近操作条目。</summary>
public sealed record RecentTxItem(string Title, int ChangeCount, DateTime Time)
{
    public string TimeText => Time.ToString("MM-dd HH:mm");
    public string DetailText => string.Format(UiResources.T("ovActDetail"), ChangeCount);
}
