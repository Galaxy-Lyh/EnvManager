using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.App.Views;
using EnvManager.Core.Config;
using EnvManager.Core.Environment;
using EnvManager.Core.Install;
using EnvManager.Core.Settings;
using EnvManager.Core.Update;
using Microsoft.Win32;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>设置页:配置导出 / 导入(第 20 步)+ 自动更新(第 22 步)。</summary>
public partial class SettingsViewModel : ObservableObject
{
    private static readonly HttpClient Http = CreateHttp();
    private readonly UpdateService _updates = new(Http);
    private readonly InteractiveUserResult _user;
    private readonly IEnvironmentRepository _repository;
    private readonly EnvTransactionRunner _runner;
    private CancellationTokenSource? _updateCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    [NotifyPropertyChangedFor(nameof(DownloadDirDisplay))]
    private string? _statusMessage;

    [ObservableProperty]
    private string _downloadDir = "";

    // 更新仓库与通道不再提供界面编辑:仓库用设置默认值,日志级别由系统自动管理
    private readonly string _updateRepo;
    private readonly string _updateChannel;

    [ObservableProperty]
    private bool _checkUpdateOnStart = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChecking))]
    [NotifyPropertyChangedFor(nameof(CanCheckUpdate))]
    private bool _updateBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateInfo))]
    private ReleaseInfo? _latestRelease;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateStatus))]
    private string? _updateStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackage))]
    private string? _downloadedPackage;

    public bool HasPackage => !string.IsNullOrEmpty(DownloadedPackage);

    public SettingsViewModel(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        _user = user;
        _repository = repository;
        _runner = runner;
        var settings = SettingsStore.Load();
        _updateRepo = string.IsNullOrWhiteSpace(settings.UpdateRepo)
            ? new AppSettings().UpdateRepo!
            : settings.UpdateRepo!.Trim();
        _updateChannel = settings.UpdateChannel == "prerelease" ? "prerelease" : "stable";
        CheckUpdateOnStart = settings.CheckUpdateOnStart;
        DownloadDir = settings.DownloadDirectory ?? "";
    }

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("EnvManager/update");
        return c;
    }

    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);
    public bool IsChecking => UpdateBusy;
    public bool CanCheckUpdate => !UpdateBusy;
    public bool HasUpdateInfo => LatestRelease is not null;
    public bool HasUpdateStatus => !string.IsNullOrEmpty(UpdateStatus);

    /// <summary>下载目录展示:未设置时显示实际生效的默认目录。</summary>
    public string DownloadDirDisplay => string.IsNullOrWhiteSpace(DownloadDir)
        ? VersionsViewModel.DefaultDownloadFolder(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData))
        : DownloadDir;

    public string VersionText =>
        $"{UiResources.T("appName")} {typeof(App).Assembly.GetName().Version} · .NET {System.Environment.Version}";

    public string CurrentVersion => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    // ---------- 第 22 步:检查 / 下载更新 ----------

    [RelayCommand]
    private Task CheckUpdateAsync() => CheckUpdateCoreAsync(manual: true);

    private async Task CheckUpdateCoreAsync(bool manual)
    {
        var repo = _updateRepo;
        if (string.IsNullOrEmpty(repo) || !repo.Contains('/'))
        {
            if (manual)
            {
                UpdateStatus = UiResources.T("stUpdateNoRepo");
            }

            return;
        }

        if (UpdateBusy)
        {
            return;
        }

        UpdateBusy = true;
        if (manual)
        {
            UpdateStatus = UiResources.T("stUpdateChecking");
        }

        try
        {
            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            _updateCts = cts;
            var res = await _updates.CheckAsync(repo, _updateChannel, CurrentVersion, cts.Token);
            var settings = SettingsStore.Load();
            settings.LastUpdateCheckAt = DateTimeOffset.Now;
            SettingsStore.Save(settings);

            if (res.Error is not null)
            {
                if (manual)
                {
                    UpdateStatus = $"{UiResources.T("stUpdateFailed")}: {res.Error}";
                }

                Log.Information("检查更新未成功(静默):{Error}", res.Error);
                return;
            }

            if (res.Latest is null)
            {
                return;
            }

            if (!res.IsNewer)
            {
                if (manual)
                {
                    UpdateStatus = string.Format(UiResources.T("stUpdateLatest"), CurrentVersion);
                }

                return;
            }

            LatestRelease = res.Latest;
            UpdateStatus = string.Format(UiResources.T("stUpdateFound"), res.Latest.Version);
            if (manual)
            {
                OnPropertyChanged(nameof(HasUpdateInfo));
            }
            else if (CheckUpdateOnStart)
            {
                // 启动后台检查发现新版本:仅记录,由界面提示条展示,不弹窗打断
                Log.Information("发现新版本 {Version},可在设置页更新", res.Latest.Version);
            }
        }
        catch (OperationCanceledException)
        {
            if (manual)
            {
                UpdateStatus = UiResources.T("stUpdateTimeout");
            }
        }
        catch (Exception ex)
        {
            UpdateStatus = $"{UiResources.T("stUpdateFailed")}: {ex.Message}";
            if (!manual)
            {
                Log.Information(ex, "启动检查更新失败(静默)");
            }
        }
        finally
        {
            _updateCts?.Dispose();
            _updateCts = null;
            UpdateBusy = false;
        }
    }

    /// <summary>供主窗口启动时调用一次静默检查。</summary>
    public Task CheckOnStartupAsync()
    {
        var settings = SettingsStore.Load();
        if (!settings.CheckUpdateOnStart || string.IsNullOrWhiteSpace(settings.UpdateRepo))
        {
            return Task.CompletedTask;
        }

        // 每天最多一次
        if (settings.LastUpdateCheckAt is { } last && (DateTimeOffset.Now - last).TotalDays < 1)
        {
            return Task.CompletedTask;
        }

        return CheckUpdateCoreAsync(manual: false);
    }

    public string UpdateNotes => LatestRelease?.Notes ?? "";

    [RelayCommand]
    private async Task DownloadUpdateAsync()
    {
        var release = LatestRelease;
        var asset = release?.Installer ?? release?.Portable;
        if (release is null || asset is null)
        {
            UpdateStatus = UiResources.T("stUpdateNoAsset");
            return;
        }

        if (UpdateBusy)
        {
            return;
        }

        UpdateBusy = true;
        UpdateStatus = UiResources.T("stUpdateDownloading");
        var utask = DownloadHub.Track($"EnvManager {release.Tag}", asset.Name, "");
        try
        {
            var settings = SettingsStore.Load();
            var dir = string.IsNullOrWhiteSpace(settings.DownloadDirectory)
                ? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
                    "EnvManager", "downloads", "update")
                : Path.Combine(settings.DownloadDirectory!, "update");
            utask.SaveDir = dir;
            var progress = new Progress<(long Done, long? Total, double? Speed)>(p =>
            {
                UpdateStatus = $"{UiResources.T("stUpdateDownloading")} {VersionsViewModel.FormatBytes(p.Done)}";
                DownloadHub.Progress(utask, p.Done, p.Total, p.Speed);
            });
            var path = await _updates.DownloadAssetAsync(asset, dir, progress, CancellationToken.None);

            // 校验 SHA256(15.3):优先用 release 的 SHA256SUMS.txt,否则回退到 GitHub 资产名内嵌校验(无则跳过)
            var expected = await _updates.FetchSha256Async(release, asset.Name, CancellationToken.None);
            if (!string.IsNullOrEmpty(expected))
            {
                DownloadHub.Stage(utask, DownloadState.Verifying);
                UpdateStatus = UiResources.T("stUpdateVerifying");
                var actual = await HashUtil.Sha256FileAsync(path, CancellationToken.None);
                if (!HashUtil.HexEquals(expected, actual))
                {
                    TryDeleteFile(path);
                    UpdateStatus = UiResources.T("stUpdateHashFail");
                    DownloadedPackage = null;
                    DownloadHub.Fail(utask, UiResources.T("stUpdateHashFail"));
                    return;
                }
            }

            DownloadedPackage = path;
            UpdateStatus = string.Format(UiResources.T("stUpdateDownloaded"), path);
            DownloadHub.Complete(utask);
            Log.Information("更新包已下载并校验:{File}", path);
        }
        catch (Exception ex)
        {
            UpdateStatus = $"{UiResources.T("stUpdateDownloadFailed")}: {ex.Message}";
            DownloadHub.Fail(utask, ex.Message);
            Log.Error(ex, "下载更新失败");
        }
        finally
        {
            UpdateBusy = false;
        }
    }

    [RelayCommand]
    private void OpenDownloadedPackage()
    {
        if (string.IsNullOrEmpty(DownloadedPackage) || !File.Exists(DownloadedPackage))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = DownloadedPackage,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            UpdateStatus = $"{UiResources.T("stUpdateLaunchFailed")}: {ex.Message}";
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // 尽力清理
        }
    }

    // ---------- 下载目录与启动检查:修改即保存 ----------

    partial void OnCheckUpdateOnStartChanged(bool value)
    {
        try
        {
            var settings = SettingsStore.Load();
            settings.CheckUpdateOnStart = value;
            SettingsStore.Save(settings);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "保存启动检查设置失败");
        }
    }

    [RelayCommand]
    private void BrowseDownloadDir()
    {
        string? folder;
        try
        {
            folder = ShellFolderPicker.Pick(UiResources.T("vrSaveDirTitle"),
                string.IsNullOrWhiteSpace(DownloadDir) ? DownloadDirDisplay : DownloadDir);
        }
        catch (Exception ex)
        {
            StatusMessage = $"{UiResources.T("stPickDirFailed")}: {ex.Message}";
            Log.Error(ex, "打开文件夹选择框失败");
            return;
        }

        if (folder is null)
        {
            return;
        }

        try
        {
            var settings = SettingsStore.Load();
            settings.DownloadDirectory = folder;
            SettingsStore.Save(settings);
            DownloadDir = folder;
            StatusMessage = string.Format(UiResources.T("stDownloadChanged"), folder);
            Log.Information("下载目录已修改:{Dir}", folder);
        }
        catch (Exception ex)
        {
            StatusMessage = $"{UiResources.T("stMirrorSaveFailed")}: {ex.Message}";
            Log.Error(ex, "保存下载目录失败");
        }
    }

    // ---------- 第 20 步:诊断 ----------

    [RelayCommand]
    private void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(App.LogDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = App.LogDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"{UiResources.T("stOpenLogsFailed")}: {ex.Message}";
            Log.Error(ex, "打开日志目录失败");
        }
    }

    [RelayCommand]
    private void ExportDiagnostics()
    {
        var save = new SaveFileDialog
        {
            Title = UiResources.T("stDiagSaveTitle"),
            Filter = "Zip (*.zip)|*.zip",
            FileName = $"envmanager-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
        };
        if (save.ShowDialog() != true)
        {
            return;
        }

        try
        {
            using var fs = File.Create(save.FileName);
            DiagnosticsPackage.Build(fs, _user, _repository);
            StatusMessage = string.Format(UiResources.T("stDiagDone"), save.FileName);
            Log.Information("已导出诊断包:{File}", save.FileName);
        }
        catch (Exception ex)
        {
            StatusMessage = $"{UiResources.T("stDiagFailed")}: {ex.Message}";
            Log.Error(ex, "导出诊断包失败");
        }
    }

    private List<EnvVarEntry> ReadAll()
    {
        var all = new List<EnvVarEntry>();
        if (_user.Success && _user.Sid is not null)
        {
            all.AddRange(_repository.ReadUserVariables(_user.Sid));
        }

        all.AddRange(_repository.ReadSystemVariables());
        return all;
    }

    // ---------- 导出 ----------

    [RelayCommand]
    private void ExportConfig()
    {
        List<EnvVarEntry> entries;
        try
        {
            entries = ReadAll();
        }
        catch (Exception ex)
        {
            StatusMessage = $"{UiResources.T("vbLoadFailed")}: {ex.Message}";
            Log.Error(ex, "导出配置时读取环境变量失败");
            return;
        }

        var rows = entries
            .Where(e => e.Kind is EnvVarKind.String or EnvVarKind.ExpandString)
            .OrderBy(e => e.Scope == EnvVarScope.User ? 0 : 1)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => new ExportDialog.ExportRow(e)
            {
                // 敏感变量默认不勾选,用户可显式勾选(导出即明文)
                IsChecked = !EnvVarSecurity.IsSensitiveName(e.Name),
            })
            .ToList();

        var dlg = new ExportDialog(rows)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dlg.ShowDialog() != true || dlg.SelectedEntries.Count == 0)
        {
            return;
        }

        var save = new SaveFileDialog
        {
            Title = UiResources.T("expSaveTitle"),
            Filter = "EnvManager config (*.json)|*.json",
            FileName = $"env-config-{DateTime.Now:yyyyMMdd-HHmmss}.json",
        };
        if (save.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var doc = ConfigDocument.Build(dlg.SelectedEntries, includeSensitive: true);
            File.WriteAllText(save.FileName, doc.ToJson());
            StatusMessage = string.Format(UiResources.T("expDone"), save.FileName, doc.Variables.Count);
            Log.Information("已导出配置:{File},共 {Count} 项", save.FileName, doc.Variables.Count);
        }
        catch (Exception ex)
        {
            StatusMessage = $"{UiResources.T("expFailed")}: {ex.Message}";
            Log.Error(ex, "导出配置失败");
        }
    }

    // ---------- 导入 ----------

    [RelayCommand]
    private void ImportConfig()
    {
        var open = new OpenFileDialog
        {
            Title = UiResources.T("impOpenTitle"),
            Filter = "EnvManager config (*.json)|*.json|All files (*.*)|*.*",
        };
        if (open.ShowDialog() != true)
        {
            return;
        }

        List<EnvVarEntry> docVars;
        try
        {
            docVars = ConfigDocument.Parse(File.ReadAllText(open.FileName));
        }
        catch (ConfigException ce)
        {
            StatusMessage = FormatConfigError(ce);
            Log.Warning("配置文件校验失败:{Kind} {Detail}", ce.Kind, ce.Detail);
            return;
        }
        catch (Exception ex)
        {
            StatusMessage = $"{UiResources.T("impReadFailed")}: {ex.Message}";
            Log.Error(ex, "读取配置文件失败");
            return;
        }

        int sensitiveSkipped = docVars.Count(e => EnvVarSecurity.IsSensitiveName(e.Name));
        docVars = docVars.Where(e => !EnvVarSecurity.IsSensitiveName(e.Name)).ToList();
        if (docVars.Count == 0)
        {
            StatusMessage = sensitiveSkipped > 0
                ? string.Format(UiResources.T("impSensitiveSkipped"), sensitiveSkipped)
                : UiResources.T("impEmptyDoc");
            return;
        }

        List<EnvVarEntry> liveVars;
        try
        {
            liveVars = ReadAll();
        }
        catch (Exception ex)
        {
            StatusMessage = $"{UiResources.T("vbLoadFailed")}: {ex.Message}";
            Log.Error(ex, "导入时读取当前环境变量失败");
            return;
        }

        var dlg = new ImportPreviewDialog(docVars, liveVars)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dlg.ShowDialog() != true || dlg.Changes.Count == 0)
        {
            if (sensitiveSkipped > 0)
            {
                StatusMessage = string.Format(UiResources.T("impSensitiveSkipped"), sensitiveSkipped);
            }

            return;
        }

        var sections = new List<ConfirmDialog.Section>
        {
            new(UiResources.T("impConfirmSummary"),
                string.Format(UiResources.T("impSummary"),
                    dlg.Changes.Count,
                    dlg.Changes.Count(c => c.Old is null),
                    dlg.Changes.Count(c => c.Old is not null && c.New is not null)), false),
            new(UiResources.T("impConfirmNote"), UiResources.T("impConfirmNoteVal"), false),
        };
        if (!ConfirmDialog.Show(dlg, UiResources.T("impConfirmTitle"),
                string.Format(UiResources.T("impConfirmOk"), dlg.Changes.Count), false, sections.ToArray()))
        {
            return;
        }

        try
        {
            _runner.Execute(string.Format(UiResources.T("impTxName"), dlg.Changes.Count), dlg.Changes);
            StatusMessage = string.Format(UiResources.T("impDone"), dlg.Changes.Count)
                + (sensitiveSkipped > 0 ? $" · {string.Format(UiResources.T("impSensitiveSkipped"), sensitiveSkipped)}" : "");
            Log.Information("已导入配置,共 {Count} 项变更", dlg.Changes.Count);
        }
        catch (EnvConflictException cf)
        {
            ShowConflict(cf);
            Log.Warning("导入检测到外部修改:{Name}", cf.Change.Name);
        }
        catch (Exception ex)
        {
            StatusMessage = $"{UiResources.T("impFailed")}: {EnvErrorText.For(ex)}";
            Log.Error(ex, "导入配置失败");
        }
    }

    private static string FormatConfigError(ConfigException ce) => ce.Kind switch
    {
        ConfigErrorKind.TooLarge => UiResources.T("cfgErrTooLarge"),
        ConfigErrorKind.InvalidJson => UiResources.T("cfgErrInvalidJson"),
        ConfigErrorKind.UnsupportedSchema => string.Format(UiResources.T("cfgErrUnsupportedSchema"), ce.Detail),
        ConfigErrorKind.InvalidName => string.Format(UiResources.T("cfgErrInvalidName"), ce.Detail),
        ConfigErrorKind.InvalidValue => string.Format(UiResources.T("cfgErrInvalidValue"), ce.Detail),
        ConfigErrorKind.InvalidKind => string.Format(UiResources.T("cfgErrInvalidKind"), ce.Detail),
        ConfigErrorKind.InvalidScope => string.Format(UiResources.T("cfgErrInvalidScope"), ce.Detail),
        ConfigErrorKind.Duplicate => string.Format(UiResources.T("cfgErrDuplicate"), ce.Detail),
        _ => UiResources.T("cfgErrInvalidJson"),
    };

    /// <summary>与变量页一致:外部修改时展示三方对比,不覆盖。</summary>
    private static void ShowConflict(EnvConflictException cf)
    {
        static string Snap(EnvVarSnapshot? s) => s is null
            ? "-"
            : $"{(s.Kind == EnvVarKind.ExpandString ? "REG_EXPAND_SZ" : "REG_SZ")}\n{s.Value}";
        ConfirmDialog.Show(null, UiResources.T("vbConflictTitle"), UiResources.T("vbConflictDismiss"), true,
            new ConfirmDialog.Section(UiResources.T("vbBaseline"), Snap(cf.Change.Old), true),
            new ConfirmDialog.Section(UiResources.T("vbLiveValue"), Snap(cf.Live), true),
            new ConfirmDialog.Section(UiResources.T("vbTargetValue"), Snap(cf.Change.New), true));
    }
}
