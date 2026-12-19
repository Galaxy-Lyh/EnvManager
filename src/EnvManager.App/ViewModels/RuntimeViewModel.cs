using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.App.Views;
using EnvManager.Core.RuntimeStacks;
using EnvManager.Core.Settings;
using EnvManager.Windows;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>运行库页(重做版):卡片列表 + 搜索 + 行内安装/全部安装。
/// 列表固定:VC++ 2005/2008/2010/2013/2015-2022(x64+x86)、.NET 8.0/10.0 Desktop/Runtime(x64)、
/// .NET Framework 4.8(系统组件,仅检测)。安装 = 下载 → 哈希/微软签名校验 → 静默安装,串行且经 DownloadHub 跟踪。</summary>
public partial class RuntimeViewModel : ObservableObject
{
    /// <summary>元数据拉取客户端:20s 超时(单渠道失败不影响整体)。</summary>
    private static readonly HttpClient CatalogHttp = CreateHttp(TimeSpan.FromSeconds(20));

    /// <summary>安装包下载客户端:大文件下载不设整体超时。</summary>
    private static readonly HttpClient DownloadHttp = CreateHttp(Timeout.InfiniteTimeSpan);

    /// <summary>只展示 8.0(存量应用)与 10.0(当前 LTS)两条线。</summary>
    private static readonly string[] DotNetChannels = ["8.0", "10.0"];

    /// <summary>VC++ 旧版年份卡(2012 官方直链不可靠,不提供安装)。</summary>
    private static readonly string[] VcLegacyYears = ["2005", "2008", "2010", "2013"];

    /// <summary>进程级扫描缓存:切页返回不重跑检测(TTL 内);「重新检测」强制刷新。</summary>
    private static readonly TimeSpan ScanCacheTtl = TimeSpan.FromMinutes(5);
    private static DateTimeOffset _lastScanAt = DateTimeOffset.MinValue;
    private static List<RuntimeProduct>? _cacheVc;
    private static List<RuntimeProduct>? _cacheDotNet;
    private static Dictionary<string, DotNetChannelRelease?>? _cacheCatalog;
    private static (bool Has48, string? Version)? _cacheFw;

    private readonly RuntimeDetectionContext _ctx;
    private readonly ProcessRunner _runner = new();
    private RuntimeInstallService _install;
    private string _installBaseDir = "";
    private CancellationTokenSource? _cts;

    // 原始数据缓存(语言切换/搜索时免重测重建卡片)
    private List<RuntimeProduct>? _vcDetected;
    private List<RuntimeProduct>? _dotNetDetected;
    private Dictionary<string, DotNetChannelRelease?>? _catalog;
    private (bool Has48, string? Version) _fw;
    private List<RuntimeCard> _allCards = [];

    public ObservableCollection<RuntimeCard> Cards { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(RedetectCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallAllCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _warning;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private bool _showProgress;

    [ObservableProperty]
    private string _busyText = "";

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private bool _indeterminate;

    [ObservableProperty]
    private string _progressText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _canCancel;

    /// <summary>下载 .NET 包时优先国内镜像(华为云),失败仍回退官方。</summary>
    [ObservableProperty]
    private bool _preferCnMirror;

    public bool IsIdle => !IsBusy;
    public bool HasWarning => !string.IsNullOrEmpty(Warning);
    public bool IsEmpty => Cards.Count == 0;
    public bool HasInstallable => _allCards.Any(c => c.CanInstall);

    partial void OnPreferCnMirrorChanged(bool value)
    {
        _install.PreferCnMirror = value;
        try
        {
            var s = SettingsStore.Load();
            s.DotNetCnMirror = value;
            SettingsStore.Save(s);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "保存镜像偏好失败");
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    public RuntimeViewModel()
    {
        var programFiles = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86);
        var x86Root = string.IsNullOrEmpty(programFilesX86)
            ? null
            : Path.Combine(programFilesX86, "dotnet");
        var sysWow = System.Environment.GetFolderPath(System.Environment.SpecialFolder.SystemX86);

        _ctx = new RuntimeDetectionContext
        {
            Fs = new FileSystemProbe(),
            Runner = _runner,
            DotnetRootX64 = Path.Combine(programFiles, "dotnet"),
            DotnetRootX86 = x86Root is not null && Directory.Exists(x86Root) ? x86Root : null,
            System32 = System.Environment.GetFolderPath(System.Environment.SpecialFolder.System),
            SysWow64 = string.IsNullOrEmpty(sysWow) ? null : sysWow,
            VcUninstallProbe = VCppUninstallScanner.Scan,
            FileVersionProbe = ProbeFileVersion,
        };

        var commonData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData);
        var settings = SettingsStore.Load();
        var dl = settings.DownloadDirectory;
        _installBaseDir = string.IsNullOrWhiteSpace(dl)
            ? VersionsViewModel.DefaultDownloadFolder(commonData)
            : dl!;
        _install = new RuntimeInstallService(
            DownloadHttp, _runner, AuthenticodeVerifier.Verify,
            Path.Combine(_installBaseDir, "runtimes"),
            Path.Combine(App.LogDirectory, "runtimes"))
        {
            PreferCnMirror = settings.DotNetCnMirror,
        };
        PreferCnMirror = settings.DotNetCnMirror;
        UiResources.LanguageChanged += OnLanguageChanged;
        _ = DetectAsync();
    }

    private static HttpClient CreateHttp(TimeSpan timeout)
    {
        var c = new HttpClient { Timeout = timeout };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("EnvManager/runtime-catalog");
        return c;
    }

    private static string? ProbeFileVersion(string path)
    {
        try
        {
            return System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---------- 检测 ----------

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task RedetectAsync() => DetectAsync(force: true);

    private async Task DetectAsync(bool force = false)
    {
        if (IsBusy)
        {
            return;
        }

        if (!force && _cacheCatalog is not null && (DateTimeOffset.Now - _lastScanAt) < ScanCacheTtl)
        {
            _vcDetected = _cacheVc;
            _dotNetDetected = _cacheDotNet;
            _catalog = _cacheCatalog;
            _fw = _cacheFw ?? (false, null);
            RebuildCards();
            WarnCatalog();
            return;
        }

        IsBusy = true;
        ShowProgress = true;
        Indeterminate = true;
        BusyText = UiResources.T("rtBusyDetecting");
        ProgressText = "";
        SetWarning(null);
        try
        {
            var catalogTask = Task.Run(FetchCatalogAsync);
            _vcDetected = await Task.Run(() => VCppDetector.Detect(_ctx));
            _dotNetDetected = await Task.Run(() => DotNetDetector.Detect(_ctx));
            _fw = await Task.Run(NetFrameworkProbe.Detect);
            _catalog = await catalogTask;
            _cacheVc = _vcDetected;
            _cacheDotNet = _dotNetDetected;
            _cacheCatalog = _catalog;
            _cacheFw = _fw;
            _lastScanAt = DateTimeOffset.Now;
            RebuildCards();
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("rtDetectFailed")}: {ex.Message}");
            Log.Error(ex, "运行库检测失败");
        }
        finally
        {
            IsBusy = false;
            ShowProgress = false;
        }

        WarnCatalog();
    }

    private void WarnCatalog()
    {
        var failed = DotNetChannels.Count(ch => _catalog?.GetValueOrDefault(ch) is null);
        if (failed > 0)
        {
            SetWarning(string.Format(UiResources.T("rtCatalogWarn"), failed));
        }
    }

    private async Task<Dictionary<string, DotNetChannelRelease?>> FetchCatalogAsync()
    {
        var tasks = DotNetChannels.Select(async ch =>
        {
            DotNetChannelRelease? release = null;
            foreach (var url in new[] { DotNetCatalog.MetadataUrl(ch), DotNetCatalog.MetadataUrlFallback(ch) })
            {
                try
                {
                    var json = await CatalogHttp.GetStringAsync(url);
                    release = DotNetCatalog.Parse(ch, json);
                    if (release is not null)
                    {
                        break;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "获取 .NET {Channel} 官方元数据失败:{Url}", ch, url);
                }
            }

            return (Channel: ch, Release: release);
        });
        var results = await Task.WhenAll(tasks);
        return results.ToDictionary(r => r.Channel, r => r.Release, StringComparer.OrdinalIgnoreCase);
    }

    private void OnLanguageChanged() => RebuildCards();

    // ---------- 卡片构建 ----------

    private void RebuildCards()
    {
        var cards = new List<RuntimeCard>();
        var vcPkgs = VCppDetector.VCppPackages()
            .ToDictionary(p => p.ProductId, StringComparer.OrdinalIgnoreCase);

        foreach (var year in VcLegacyYears)
        {
            cards.Add(BuildVcCard($"vc{year}",
                $"Microsoft Visual C++ {year} Redistributable", vcPkgs));
        }

        cards.Add(BuildVcCard("vc2015-2022",
            "Microsoft Visual C++ 2015-2022 Redistributable", vcPkgs));

        var dotNetRows = DotNetCatalog.BuildDotNetRows(
            _dotNetDetected ?? [], _catalog ?? new Dictionary<string, DotNetChannelRelease?>());
        foreach (var ch in DotNetChannels)
        {
            cards.Add(BuildDotNetCard(dotNetRows, $"dotnet-desktop-{ch}-x64", $".NET Desktop Runtime {ch}"));
            cards.Add(BuildDotNetCard(dotNetRows, $"dotnet-runtime-{ch}-x64", $".NET Runtime {ch}"));
        }

        cards.Add(BuildFrameworkCard());
        _allCards = cards;
        ApplyFilter();
    }

    /// <summary>VC++ 一张卡含 x64/x86 两个徽标;任一架构缺失即可安装,徽标颜色区分已装架构。</summary>
    private RuntimeCard BuildVcCard(string idPrefix, string name, Dictionary<string, RuntimePackage> vcPkgs)
    {
        var x64 = _vcDetected?.FirstOrDefault(r => r.Id.Equals($"{idPrefix}-x64", StringComparison.OrdinalIgnoreCase));
        var x86 = _vcDetected?.FirstOrDefault(r => r.Id.Equals($"{idPrefix}-x86", StringComparison.OrdinalIgnoreCase));
        var inst64 = x64?.Status == RuntimeDetectionStatus.Installed;
        var inst86 = x86?.Status == RuntimeDetectionStatus.Installed;

        var missing = new List<RuntimePackage>();
        if (!inst64 && vcPkgs.TryGetValue($"{idPrefix}-x64", out var p64))
        {
            missing.Add(p64);
        }

        if (!inst86 && vcPkgs.TryGetValue($"{idPrefix}-x86", out var p86))
        {
            missing.Add(p86);
        }

        var allInstalled = inst64 && inst86;
        var detail = allInstalled
            ? (new[] { x64?.InstalledVersion, x86?.InstalledVersion }
                .Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().DefaultIfEmpty("-").Aggregate((a, b) => $"{a} / {b}") ?? "-")
            : "";

        return new RuntimeCard
        {
            Id = idPrefix,
            Name = name,
            Icon = "vcpp",
            Badges = [new ArchBadge("x64", inst64), new ArchBadge("x86", inst86)],
            Detail = detail,
            StatusText = UiResources.T(allInstalled ? "rtStatusInstalled" : "rtStatusNotInstalled"),
            StatusKind = allInstalled ? "ok" : "none",
            CanInstall = missing.Count > 0,
            Packages = missing,
            InstallText = UiResources.T("rtInstall"),
            InstallRequested = InstallCardAsync,
        };
    }

    private RuntimeCard BuildDotNetCard(
        List<(RuntimeProduct Product, RuntimePackage? Package)> rows, string id, string name)
    {
        var hit = rows.FirstOrDefault(r => r.Product.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        var product = hit.Product;
        var pkg = hit.Package;
        var installed = product?.Status is RuntimeDetectionStatus.Installed or RuntimeDetectionStatus.UpdateAvailable;

        var (kind, text, installText) = product?.Status switch
        {
            RuntimeDetectionStatus.Installed => ("ok", "rtStatusInstalled", ""),
            RuntimeDetectionStatus.UpdateAvailable => ("warn", "rtStatusUpdate", "rtUpdate"),
            RuntimeDetectionStatus.NotInstalled => ("none", "rtStatusNotInstalled", "rtInstall"),
            RuntimeDetectionStatus.EndOfSupport => ("eol", "rtStatusEol", ""),
            _ => ("none", "rtStatusNotInstalled", ""),
        };

        var detail = product is null
            ? ""
            : installed && !string.IsNullOrWhiteSpace(product.InstalledVersion)
                ? product.InstalledVersion
                : product.Version;

        return new RuntimeCard
        {
            Id = id,
            Name = name,
            Icon = "dotnet",
            Badges = [new ArchBadge("x64", installed)],
            Detail = detail,
            StatusText = UiResources.T(text),
            StatusKind = kind,
            CanInstall = pkg is not null,
            Packages = pkg is null ? [] : [pkg],
            InstallText = installText.Length > 0 ? UiResources.T(installText) : "",
            InstallRequested = InstallCardAsync,
        };
    }

    private RuntimeCard BuildFrameworkCard()
    {
        var (has48, ver) = _fw;
        return new RuntimeCard
        {
            Id = "netfx-48",
            Name = ".NET Framework 4.8",
            Icon = "dotnet",
            Badges = [],
            Detail = has48 ? ver ?? "" : UiResources.T("rtFwNote"),
            StatusText = UiResources.T(has48 ? "rtStatusInstalled" : "rtStatusNotInstalled"),
            StatusKind = has48 ? "ok" : "none",
            CanInstall = false,
            Packages = [],
            InstallText = "",
            InstallRequested = InstallCardAsync,
        };
    }

    private void ApplyFilter()
    {
        var q = SearchText.Trim();
        Cards.Clear();
        foreach (var c in _allCards)
        {
            if (q.Length == 0 || c.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                Cards.Add(c);
            }
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    // ---------- 安装 ----------

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task InstallAllAsync()
    {
        var targets = _allCards.Where(c => c.CanInstall).ToList();
        if (targets.Count == 0)
        {
            SetWarning(UiResources.T("rtNothingToInstall"));
            return;
        }

        var sections = targets.Select(c => new ConfirmDialog.Section(
            c.Name,
            string.Join("\n", c.Packages.Select(p => $"{p.Url}  →  {p.FileName}")), false)).ToList();
        if (!ConfirmDialog.Show(null, UiResources.T("rtInstallTitle"), UiResources.T("rtInstallConfirm"), false,
                [.. sections]))
        {
            return;
        }

        await RunInstallAsync(targets);
    }

    private async Task InstallCardAsync(RuntimeCard card)
    {
        if (IsBusy)
        {
            SetWarning(UiResources.T("rtBusyOther"));
            return;
        }

        await RunInstallAsync([card]);
    }

    private async Task RunInstallAsync(List<RuntimeCard> targets)
    {
        // 首次下载先让用户选保存位置(已设置过则直接复用);换目录后重建安装服务
        var dl = DownloadFolderPicker.PickOnce();
        if (dl is null)
        {
            SetWarning(UiResources.T("vrCancelled"));
            return;
        }

        if (!string.Equals(dl, _installBaseDir, StringComparison.OrdinalIgnoreCase))
        {
            _installBaseDir = dl;
            _install = new RuntimeInstallService(
                DownloadHttp, _runner, AuthenticodeVerifier.Verify,
                Path.Combine(dl, "runtimes"), Path.Combine(App.LogDirectory, "runtimes"))
            {
                PreferCnMirror = PreferCnMirror,
            };
        }

        var cts = new CancellationTokenSource();
        _cts = cts;
        IsBusy = true;
        ShowProgress = true;
        CanCancel = true;
        SetWarning(null);
        foreach (var c in _allCards)
        {
            c.Busy = true;
        }

        var needsReboot = false;
        var okCount = 0;
        var failures = new List<string>();
        try
        {
            foreach (var card in targets)
            {
                if (cts.IsCancellationRequested)
                {
                    break;
                }

                foreach (var pkg in card.Packages)
                {
                    if (cts.IsCancellationRequested)
                    {
                        break;
                    }

                    BusyText = string.Format(UiResources.T("rtInstalling"), card.Name);
                    Percent = 0;
                    Indeterminate = false;
                    ProgressText = UiResources.T("rtStageDownload");

                    var task = DownloadHub.Track(card.Name, pkg.FileName, "", cts.Cancel);
                    string packagePath;
                    try
                    {
                        var progress = new Progress<(long Done, long? Total, double? SpeedBps)>(p =>
                        {
                            ApplyDownloadProgress(p);
                            DownloadHub.Progress(task, p.Done, p.Total, p.SpeedBps);
                        });
                        packagePath = await _install.DownloadAsync(pkg, progress, cts.Token);
                        task.SaveDir = Path.GetDirectoryName(packagePath) ?? "";
                    }
                    catch (OperationCanceledException)
                    {
                        DownloadHub.Cancelled(task);
                        SetWarning(UiResources.T("rtCancelled"));
                        break;
                    }
                    catch (Exception ex)
                    {
                        DownloadHub.Fail(task, ex.Message);
                        failures.Add($"{card.Name}: {UiResources.T("rtNetFail")} {ex.Message}");
                        Log.Warning(ex, "运行库下载失败:{Product}", pkg.ProductId);
                        continue;
                    }

                    DownloadHub.Stage(task, DownloadState.Verifying);
                    Indeterminate = true;
                    ProgressText = UiResources.T("rtStageVerify");
                    var (ok, error) = await _install.VerifyAsync(packagePath, pkg);
                    if (!ok)
                    {
                        DownloadHub.Fail(task, TranslateError(error));
                        failures.Add($"{card.Name}: {TranslateError(error)}");
                        continue;
                    }

                    // 安装已开始:不再提供取消(不强杀正在运行的安装器)
                    DownloadHub.Stage(task, DownloadState.Installing);
                    task.CancelAction = null;
                    CanCancel = false;
                    ProgressText = UiResources.T("rtStageInstall");
                    var res = await Task.Run(() => _install.Install(pkg, packagePath, redetect: () => false));
                    needsReboot |= res.RequiresReboot;
                    if (res.ErrorCode is null)
                    {
                        DownloadHub.Complete(task);
                        okCount++;
                    }
                    else
                    {
                        DownloadHub.Fail(task, TranslateError(res.ErrorCode));
                        failures.Add($"{card.Name}: {TranslateError(res.ErrorCode)}");
                    }
                }
            }
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            CanCancel = false;
            ShowProgress = false;
            IsBusy = false;
            foreach (var c in _allCards)
            {
                c.Busy = false;
            }
        }

        await DetectAsync(force: true);

        if (failures.Count == 0)
        {
            if (okCount > 0)
            {
                SetWarning(needsReboot
                    ? $"{string.Format(UiResources.T("rtDoneOk"), okCount)} {UiResources.T("rtRebootPrompt")}"
                    : string.Format(UiResources.T("rtDoneOk"), okCount));
            }
        }
        else
        {
            var msg = $"{UiResources.T("rtDoneFail")} {string.Join("; ", failures)}";
            if (needsReboot)
            {
                msg += " " + UiResources.T("rtRebootPrompt");
            }

            SetWarning(msg);
        }
    }

    private void ApplyDownloadProgress((long Done, long? Total, double? SpeedBps) p)
    {
        Indeterminate = false;
        if (p.Total is > 0 and var total)
        {
            Percent = p.Done * 100.0 / total;
            ProgressText = $"{VersionsViewModel.FormatBytes(p.Done)} / {VersionsViewModel.FormatBytes(total)}";
        }
        else
        {
            ProgressText = VersionsViewModel.FormatBytes(p.Done);
        }

        if (p.SpeedBps is > 0 and var speed)
        {
            ProgressText += " · " + VersionsViewModel.FormatBytes((long)speed) + "/s";
        }
    }

    /// <summary>错误码经语言键翻译;rtErrCode{N} 无键时原样显示。</summary>
    private static string TranslateError(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return UiResources.T("rtResultFailed");
        }

        var text = UiResources.T(code);
        return text == code ? code : text;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _cts?.Cancel();
        ProgressText = UiResources.T("rtCancelling");
    }

    private void SetWarning(string? message)
    {
        Warning = message;
        OnPropertyChanged(nameof(HasWarning));
    }
}

/// <summary>运行库卡片:名称 + 架构徽标 + 状态 + 行内安装。</summary>
public sealed partial class RuntimeCard : ObservableObject
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>图标风格:"vcpp" / "dotnet"。</summary>
    public required string Icon { get; init; }

    public IReadOnlyList<ArchBadge> Badges { get; init; } = [];
    public bool HasBadges => Badges.Count > 0;
    public string Detail { get; init; } = "";
    public bool HasDetail => Detail.Length > 0;
    public string StatusText { get; init; } = "";

    /// <summary>状态配色类别:XAML 触发器取色。ok=绿 / none=灰 / warn=橙 / eol=灰。</summary>
    public string StatusKind { get; init; } = "none";

    public bool CanInstall { get; init; }
    public IReadOnlyList<RuntimePackage> Packages { get; init; } = [];
    public string InstallText { get; init; } = "";

    /// <summary>本卡安装进行中(含全局忙:任一安装时所有按钮禁用)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallLabel))]
    [NotifyPropertyChangedFor(nameof(IsButtonEnabled))]
    private bool _busy;

    public string InstallLabel => Busy ? UiResources.T("rtBusyInstall") : InstallText;
    public bool IsButtonEnabled => !Busy;

    public Func<RuntimeCard, Task>? InstallRequested { get; init; }

    [RelayCommand]
    private Task Install() => InstallRequested?.Invoke(this) ?? Task.CompletedTask;
}

/// <summary>架构徽标(已装/未装着色)。</summary>
public sealed record ArchBadge(string Text, bool Installed);
