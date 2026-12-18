using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.App.Views;
using EnvManager.Core.Environment;
using EnvManager.Core.Services;
using EnvManager.Core.Tools;
using EnvManager.Windows;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>检测页:后台运行工具检测(HOME → PATH → 常见目录),可取消;支持一键把工具目录加入用户 PATH;
/// 并列出/控制 MySQL Windows 服务(第 19 步)。</summary>
public partial class DetectViewModel : ObservableObject
{
    private const int ServiceTimeoutMs = 30_000;

    private readonly InteractiveUserResult _user;
    private readonly IEnvironmentRepository _repository;
    private readonly EnvTransactionRunner _runner;
    private readonly IWindowsServiceManager _svc = new MySqlServiceManager();
    private CancellationTokenSource? _cts;
    private List<ToolInfo> _results = [];
    private IReadOnlyList<WindowsServiceInfo> _serviceList = [];
    private readonly Dictionary<string, string?> _serviceNotes = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<ToolCard> Tools { get; } = [];
    public ObservableCollection<ServiceCard> Services { get; } = [];
    public ObservableCollection<CommonAppCard> CommonApps { get; } = [];

    [ObservableProperty]
    private bool _commonLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetecting))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _detecting;

    [ObservableProperty]
    private bool _servicesLoading;

    [ObservableProperty]
    private string? _warning;

    public DetectViewModel(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        _user = user;
        _repository = repository;
        _runner = runner;
        UiResources.LanguageChanged += RebuildCards;
        _ = RunAsync();
        _ = LoadServicesAsync();
        _ = LoadCommonAsync();
    }

    public bool HasWarning => !string.IsNullOrEmpty(Warning);
    public bool IsDetecting => Detecting;
    public bool IsIdle => !Detecting;
    public bool HasServices => Services.Count > 0;

    [RelayCommand]
    private Task DetectAsync() => RunAsync();

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    private async Task RunAsync()
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        Detecting = true;
        Warning = null;
        OnPropertyChanged(nameof(HasWarning));
        try
        {
            var snap = await ToolContextFactory.CreateAsync(_user, _repository);
            cts.Token.ThrowIfCancellationRequested();
            var results = await Task.Run(() => new ToolDetectionService().DetectAll(snap.Ctx), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            _results = results;
            RebuildCards();
            Log.Information("工具检测完成:{Count} 项", results.Count);
        }
        catch (OperationCanceledException)
        {
            // 用户取消
        }
        catch (Exception ex)
        {
            Warning = $"{UiResources.T("dtDetectFailed")}: {ex.Message}";
            OnPropertyChanged(nameof(HasWarning));
            Log.Error(ex, "工具检测失败");
        }
        finally
        {
            Detecting = false;
        }
    }

    private void RebuildCards()
    {
        Tools.Clear();
        foreach (var r in _results)
        {
            Tools.Add(new ToolCard(r));
        }

        RebuildServices();
    }

    // ---------- 第 19 步:MySQL 服务控制 ----------

    [RelayCommand]
    private Task RefreshServicesAsync() => LoadServicesAsync();

    [RelayCommand]
    private Task RefreshCommonAsync() => LoadCommonAsync();

    private async Task LoadCommonAsync()
    {
        CommonLoading = true;
        try
        {
            var list = await Task.Run(CommonSoftwareProbe.Detect);
            CommonApps.Clear();
            foreach (var info in list)
            {
                CommonApps.Add(new CommonAppCard(info));
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "常用软件检测失败");
        }
        finally
        {
            CommonLoading = false;
        }
    }

    private async Task LoadServicesAsync()
    {
        ServicesLoading = true;
        try
        {
            _serviceList = await Task.Run(() => _svc.ListMySqlServices());
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "查询 MySQL 服务失败");
            _serviceList = [];
        }

        ServicesLoading = false;
        RebuildServices();
    }

    private void RebuildServices()
    {
        Services.Clear();
        foreach (var s in _serviceList)
        {
            var card = new ServiceCard(s);
            card.Note = _serviceNotes.GetValueOrDefault(s.Name);
            card.StartRequested = c => RunServiceOpAsync(c, "start");
            card.StopRequested = c => RunServiceOpAsync(c, "stop");
            card.RestartRequested = c => RunServiceOpAsync(c, "restart");
            Services.Add(card);
        }

        OnPropertyChanged(nameof(HasServices));
    }

    private async Task RunServiceOpAsync(ServiceCard card, string op)
    {
        if (card.Busy)
        {
            return;
        }

        if (op is "stop" or "restart")
        {
            var title = op == "stop"
                ? string.Format(UiResources.T("svStopTitle"), card.Name)
                : string.Format(UiResources.T("svRestartTitle"), card.Name);
            var warn = op == "stop" ? UiResources.T("svStopWarn") : UiResources.T("svRestartWarn");
            var ok = op == "stop" ? UiResources.T("svStopOk") : UiResources.T("svRestartOk");
            if (!ConfirmDialog.Show(null, title, ok, true,
                    [new ConfirmDialog.Section("", warn, false)]))
            {
                return;
            }
        }

        card.Busy = true;
        card.Note = null;
        _serviceNotes.Remove(card.Name);
        try
        {
            var final = await Task.Run(() => op switch
            {
                "start" => _svc.Start(card.Name, ServiceTimeoutMs),
                "stop" => _svc.Stop(card.Name, ServiceTimeoutMs),
                _ => _svc.Restart(card.Name, ServiceTimeoutMs),
            });
            if (final == ServiceState.Pending)
            {
                _serviceNotes[card.Name] = UiResources.T("svStillPending");
            }

            Log.Information("MySQL 服务操作 {Op}:{Name} → {State}", op, card.Name, final);
        }
        catch (Exception ex)
        {
            _serviceNotes[card.Name] = $"{UiResources.T("svOpFailed")}: {ex.Message}";
            Log.Error(ex, "服务操作失败:{Op} {Name}", op, card.Name);
        }
        finally
        {
            card.Busy = false;
        }

        await LoadServicesAsync();
    }

    // ---------- 第 16 步:把工具目录加入用户 PATH(走事务/快照,可撤销) ----------

    /// <summary>未安装工具 → 页内弹出"下载安装"对话框:选版本/下载源,装完自动写 HOME + 用户 PATH。</summary>
    [RelayCommand]
    private async Task DownloadToolAsync(ToolCard? card)
    {
        var spec = ToolCatalog.Switchable
            .Concat(ToolCatalog.Downloadable)
            .FirstOrDefault(s => s.Key == card?.Info.Key);
        if (spec is null)
        {
            return;
        }

        var dlg = new ToolInstallDialog(spec, _user, _repository, _runner)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
        };
        if (dlg.ShowDialog() == true)
        {
            SetWarning(dlg.ResultNote ?? string.Format(UiResources.T("diDone"), spec.Name, dlg.InstalledVersion));
            await RunAsync();
        }
    }

    [RelayCommand]
    private async Task FixPathAsync(ToolCard? card)
    {
        var info = card?.Info;
        var dir = info?.CommandPath is null ? null : Path.GetDirectoryName(info.CommandPath);
        if (info is null || dir is null)
        {
            return;
        }

        if (!_user.Success || _user.Sid is null)
        {
            SetWarning(UiResources.T("dtFixNoUser"));
            return;
        }

        try
        {
            var entries = await Task.Run(() => _repository.ReadUserVariables(_user.Sid));
            var pathEntry = entries.FirstOrDefault(e => e.Name.Equals("Path", StringComparison.OrdinalIgnoreCase));
            var list = PathParser.Split(pathEntry?.RawValue);
            var norm = PathParser.NormalizeForCompare(dir);
            if (list.Any(x => PathParser.NormalizeForCompare(x) == norm))
            {
                SetWarning(UiResources.T("dtFixAlready"));
                return;
            }

            var sections = new[]
            {
                new ConfirmDialog.Section(UiResources.T("dtFixTarget"), dir, true),
                new ConfirmDialog.Section("", string.Format(UiResources.T("dtFixHint"), info.Name), false),
            };
            if (!ConfirmDialog.Show(null, UiResources.T("dtFixTitle"), UiResources.T("dtFixConfirm"), false, sections))
            {
                return;
            }

            _runner.Execute(UiResources.T("dtFixTx"),
            [
                new EnvChange
                {
                    Scope = EnvVarScope.User,
                    Name = "Path",
                    Old = pathEntry is null ? null : new EnvVarSnapshot(pathEntry.Kind, pathEntry.RawValue),
                    New = new EnvVarSnapshot(pathEntry?.Kind ?? EnvVarKind.ExpandString, PathParser.Join([.. list, dir])),
                },
            ]);
            Log.Information("已把 {Dir} 加入用户 PATH", dir);
            await RunAsync();
        }
        catch (EnvConflictException)
        {
            SetWarning(UiResources.T("ptConflict"));
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("dtFixFailed")}: {ex.Message}");
            Log.Error(ex, "修复 PATH 失败:{Dir}", dir);
        }
    }

    private void SetWarning(string message)
    {
        Warning = message;
        OnPropertyChanged(nameof(HasWarning));
    }
}

/// <summary>检测页工具卡片显示模型。</summary>
public sealed class ToolCard
{
    public ToolCard(ToolInfo info) => Info = info;

    public ToolInfo Info { get; }
    public string Name => Info.Name;

    public string StatusText => UiResources.T(Info.Status switch
    {
        ToolStatus.Installed => "dtStatusInstalled",
        ToolStatus.FoundNotOnPath => "dtStatusNotOnPath",
        ToolStatus.NotInstalled => "dtStatusNotInstalled",
        ToolStatus.Timeout => "dtStatusTimeout",
        _ => "dtStatusFailed",
    });

    public string Severity => Info.Status switch
    {
        ToolStatus.Installed => "ok",
        ToolStatus.FoundNotOnPath => "warn",
        ToolStatus.NotInstalled => "muted",
        _ => "danger",
    };

    public bool HasVersion => !string.IsNullOrEmpty(Info.Version);
    public string VersionText => Info.Version ?? "";
    public bool HasPath => !string.IsNullOrEmpty(Info.CommandPath);
    public string PathText => Info.CommandPath ?? "";
    public bool HasHome => !string.IsNullOrEmpty(Info.HomePath);
    public string HomeText => $"{Info.HomeVar} = {Info.HomePath}";
    public bool HasReason => !string.IsNullOrEmpty(ReasonText);

    public string ReasonText => Info.DetailKey is not null
        ? UiResources.T(Info.DetailKey)
        : Info.Detail ?? "";

    /// <summary>已安装但不在 PATH:提供一键修复。</summary>
    public bool CanFix => Info.Status == ToolStatus.FoundNotOnPath && !string.IsNullOrEmpty(Info.CommandPath);

    /// <summary>可管理工具未安装:提供"下载安装"跳转版本页。</summary>
    public bool CanDownload => Info.Status == ToolStatus.NotInstalled
                               && Info.Key is "java" or "maven" or "node" or "git" or "mysql" or "ffmpeg";
}

/// <summary>检测页 MySQL 服务卡片。</summary>
public sealed partial class ServiceCard : ObservableObject
{
    public ServiceCard(WindowsServiceInfo info) => Info = info;

    public WindowsServiceInfo Info { get; }
    public string Name => Info.Name;
    public string DisplayName => Info.DisplayName;

    public string StateText => UiResources.T(Info.State switch
    {
        ServiceState.Running => "svStateRunning",
        ServiceState.Stopped => "svStateStopped",
        ServiceState.Paused => "svStatePaused",
        ServiceState.Pending => "svStatePending",
        ServiceState.NotFound => "svStateNotFound",
        _ => "svStateUnknown",
    });

    public string StartTypeText => UiResources.T(Info.StartType switch
    {
        ServiceStartType.Automatic => "svStartTypeAuto",
        ServiceStartType.Manual => "svStartTypeManual",
        ServiceStartType.Disabled => "svStartTypeDisabled",
        ServiceStartType.Boot => "svStartTypeBoot",
        ServiceStartType.System => "svStartTypeSystem",
        _ => "svStartTypeUnknown",
    });

    /// <summary>ok / danger / warn / muted,驱动徽章颜色。</summary>
    public string Severity => Info.State switch
    {
        ServiceState.Running => "ok",
        ServiceState.Pending => "warn",
        ServiceState.Stopped => "muted",
        _ => "danger",
    };

    [ObservableProperty]
    private bool _busy;

    [ObservableProperty]
    private string? _note;

    public bool HasNote => !string.IsNullOrEmpty(Note);
    public bool CanStart => Info.State == ServiceState.Stopped && !Busy;
    public bool CanStop => Info.State == ServiceState.Running && !Busy;
    public bool CanRestart => Info.State is ServiceState.Running or ServiceState.Stopped && !Busy;

    partial void OnBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanRestart));
    }

    partial void OnNoteChanged(string? value) => OnPropertyChanged(nameof(HasNote));

    public Func<ServiceCard, Task>? StartRequested { get; set; }
    public Func<ServiceCard, Task>? StopRequested { get; set; }
    public Func<ServiceCard, Task>? RestartRequested { get; set; }

    [RelayCommand]
    private Task Start() => StartRequested?.Invoke(this) ?? Task.CompletedTask;

    [RelayCommand]
    private Task Stop() => StopRequested?.Invoke(this) ?? Task.CompletedTask;

    [RelayCommand]
    private Task Restart() => RestartRequested?.Invoke(this) ?? Task.CompletedTask;
}

/// <summary>常用软件卡片:仅检测安装状态,未安装时按钮跳官方下载页(不代装、不切版本)。</summary>
public sealed partial class CommonAppCard : ObservableObject
{
    public CommonAppCard(CommonSoftwareInfo info)
    {
        Info = info;
        Name = info.Name;
        Glyph = info.Glyph;
        Installed = info.Installed;
        PathText = info.Installed
            ? info.InstallPath ?? UiResources.T("caInstalledNoPath")
            : UiResources.T("caNotInstalled");
    }

    public CommonSoftwareInfo Info { get; }
    public string Name { get; }
    public string Glyph { get; }
    public bool Installed { get; }
    public string PathText { get; }

    [RelayCommand]
    private void OpenOfficial()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Info.DownloadUrl)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开官方下载页失败:{Url}", Info.DownloadUrl);
        }
    }
}
