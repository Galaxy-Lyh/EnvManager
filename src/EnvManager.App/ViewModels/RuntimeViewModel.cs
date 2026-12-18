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
using EnvManager.Core.Install;
using EnvManager.Core.RuntimeStacks;
using EnvManager.Core.Settings;
using EnvManager.Windows;
using Microsoft.Win32;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>运行库页(24 章):检测 .NET / Visual C++ / DirectX 旧组件,按勾选串行下载安装;
/// 并提供本机工具(方式 A)与自定义安装适配器(方式 B)修复入口。</summary>
public partial class RuntimeViewModel : ObservableObject
{
    /// <summary>元数据拉取客户端:20s 超时(单渠道失败不影响整体)。</summary>
    private static readonly HttpClient CatalogHttp = CreateHttp(TimeSpan.FromSeconds(20));

    /// <summary>安装包下载客户端:大文件下载不设整体超时。</summary>
    private static readonly HttpClient DownloadHttp = CreateHttp(Timeout.InfiniteTimeSpan);

    /// <summary>进程级扫描缓存:切页返回不重跑检测与 dxdiag(TTL 内);「重新检测」强制刷新。</summary>
    private static readonly TimeSpan ScanCacheTtl = TimeSpan.FromMinutes(5);
    private static DateTimeOffset _lastScanAt = DateTimeOffset.MinValue;
    private static List<RuntimeProduct>? _cacheDotNet;
    private static List<RuntimeProduct>? _cacheVc;
    private static List<RuntimeProduct>? _cacheDx;
    private static Dictionary<string, DotNetChannelRelease?>? _cacheCatalog;
    private static DxdiagInfo? _cacheDxInfo;
    private static string? _cacheDxCheckedAt;

    private readonly RuntimeDetectionContext _ctx;
    private readonly ProcessRunner _runner = new();
    private RuntimeInstallService _install;
    private string _installBaseDir = "";
    private readonly string _adapterFile;
    private CancellationTokenSource? _cts;

    // 语言切换重建用的原始数据缓存
    private List<RuntimeProduct>? _dotNetDetected;
    private List<RuntimeProduct>? _vcDetected;
    private List<RuntimeProduct>? _dxDetected;
    private Dictionary<string, DotNetChannelRelease?>? _catalog;
    private DxdiagInfo? _dxInfo;
    private string? _dxCheckedAt;
    private readonly HashSet<string> _selectedIds = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<RuntimeRow> DotNetRows { get; } = [];
    public ObservableCollection<RuntimeRow> VcRows { get; } = [];
    public ObservableCollection<RuntimeRow> DxRows { get; } = [];
    public ObservableCollection<GpuRow> Gpus { get; } = [];
    public ObservableCollection<AdapterRow> Adapters { get; } = [];
    public ObservableCollection<ResultRow> Results { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(RedetectCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(LaunchLocalToolCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddAdapterCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _warning;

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

    [ObservableProperty]
    private string _cancelText = "";

    [ObservableProperty]
    private bool _rebootPromptVisible;

    /// <summary>dxdiag 诊断信息是否仍在后台获取中。</summary>
    [ObservableProperty]
    private bool _dxPending = true;

    /// <summary>下载 .NET 包时优先国内镜像(华为云),失败仍回退官方。</summary>
    [ObservableProperty]
    private bool _preferCnMirror;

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

    public bool IsIdle => !IsBusy;
    public bool HasWarning => !string.IsNullOrEmpty(Warning);
    public bool HasDxInfo => _dxInfo is not null;
    public bool HasDxGpus => _dxInfo is { Gpus.Count: > 0 };
    public bool HasResults => Results.Count > 0;
    public bool HasAdapters => Adapters.Count > 0;

    public string DxOsText => _dxInfo?.OsVersion ?? "-";
    public string DxDiagVersionText => _dxInfo?.DxDiagVersion ?? "-";
    public string DirectXVersionText => _dxInfo?.DirectXVersion ?? "-";
    public string DxCheckedAtText => _dxCheckedAt ?? "";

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
        _adapterFile = Path.Combine(App.SettingsDirectory, "adapters.json");

        Results.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasResults));
        Adapters.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasAdapters));
        PreferCnMirror = settings.DotNetCnMirror;
        LoadAdapters();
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
            return FileVersionInfo.GetVersionInfo(path).FileVersion;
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

        if (!force && _cacheCatalog is not null
            && (DateTimeOffset.Now - _lastScanAt) < ScanCacheTtl)
        {
            _dotNetDetected = _cacheDotNet;
            _vcDetected = _cacheVc;
            _dxDetected = _cacheDx;
            _catalog = _cacheCatalog;
            RebuildRows(preserveSelection: false);
            var cachedFailed = DotNetCatalog.Channels.Count(ch => _catalog.GetValueOrDefault(ch) is null);
            if (cachedFailed > 0)
            {
                SetWarning(string.Format(UiResources.T("rtCatalogWarn"), cachedFailed));
            }

            _ = RefreshDxInfoAsync();
            return;
        }

        IsBusy = true;
        ShowProgress = true;
        Indeterminate = true;
        CanCancel = false;
        CancelText = UiResources.T("rtWaitInstall");
        BusyText = UiResources.T("rtBusyDetecting");
        ProgressText = "";
        SetWarning(null);
        var failedChannels = 0;
        try
        {
            var catalogTask = FetchCatalogAsync();
            _dotNetDetected = await Task.Run(() => DotNetDetector.Detect(_ctx));
            _vcDetected = await Task.Run(() => VCppDetector.Detect(_ctx));
            _dxDetected = await Task.Run(() => DirectXDetector.DetectLegacy(_ctx));
            _catalog = await catalogTask;
            failedChannels = DotNetCatalog.Channels.Count(ch => _catalog.GetValueOrDefault(ch) is null);
            _cacheDotNet = _dotNetDetected;
            _cacheVc = _vcDetected;
            _cacheDx = _dxDetected;
            _cacheCatalog = _catalog;
            _lastScanAt = DateTimeOffset.Now;
            RebuildRows(preserveSelection: false);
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

        if (failedChannels > 0)
        {
            SetWarning(string.Format(UiResources.T("rtCatalogWarn"), failedChannels));
        }

        _ = RefreshDxInfoAsync();
    }

    private static async Task<Dictionary<string, DotNetChannelRelease?>> FetchCatalogAsync()
    {
        var tasks = DotNetCatalog.Channels.Select(async ch =>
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

    /// <summary>dxdiag 耗时较长,后台单独刷新诊断卡,不阻塞分区行渲染。</summary>
    private async Task RefreshDxInfoAsync()
    {
        if (_cacheDxInfo is not null && (DateTimeOffset.Now - _lastScanAt) < ScanCacheTtl)
        {
            _dxInfo = _cacheDxInfo;
            _dxCheckedAt = _cacheDxCheckedAt;
            DxPending = false;
            OnPropertyChanged(nameof(HasDxInfo));
            OnPropertyChanged(nameof(HasDxGpus));
            OnPropertyChanged(nameof(DxOsText));
            OnPropertyChanged(nameof(DxDiagVersionText));
            OnPropertyChanged(nameof(DirectXVersionText));
            OnPropertyChanged(nameof(DxCheckedAtText));
            Gpus.Clear();
            foreach (var g in _cacheDxInfo.Gpus)
            {
                Gpus.Add(new GpuRow(g.Name, g.DriverVersion, g.DriverDate, g.WddmVersion));
            }

            return;
        }

        DxPending = true;
        var info = await Task.Run(() =>
        {
            var xml = DxdiagRunner.RunXml(90000);
            return xml is null ? null : DxdiagReport.Parse(xml);
        });
        await System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _dxInfo = info;
            _dxCheckedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            _cacheDxInfo = info;
            _cacheDxCheckedAt = _dxCheckedAt;
            DxPending = false;
            Gpus.Clear();
            foreach (var g in info?.Gpus ?? [])
            {
                Gpus.Add(new GpuRow(g.Name, g.DriverVersion, g.DriverDate, g.WddmVersion));
            }

            OnPropertyChanged(nameof(HasDxInfo));
            OnPropertyChanged(nameof(HasDxGpus));
            OnPropertyChanged(nameof(DxOsText));
            OnPropertyChanged(nameof(DxDiagVersionText));
            OnPropertyChanged(nameof(DirectXVersionText));
            OnPropertyChanged(nameof(DxCheckedAtText));
        });
    }

    private void OnLanguageChanged()
    {
        RebuildRows(preserveSelection: true);
        foreach (var a in Adapters)
        {
            a.RefreshTexts();
        }
    }

    /// <summary>按缓存重建三个分区行;preserveSelection=true(语言切换)时按产品 Id 保留勾选。</summary>
    private void RebuildRows(bool preserveSelection)
    {
        var keep = preserveSelection ? new HashSet<string>(_selectedIds) : null;
        _selectedIds.Clear();
        DotNetRows.Clear();
        VcRows.Clear();
        DxRows.Clear();

        var rows = DotNetCatalog.BuildDotNetRows(
            _dotNetDetected ?? [], _catalog ?? new Dictionary<string, DotNetChannelRelease?>());
        foreach (var (product, package) in rows)
        {
            var p = product;
            // 元数据缺失渠道:用内置 FallbackLifecycle 兜底支持阶段(24.4)
            if (p.SupportPhase == RuntimeSupportPhase.Unknown
                && ChannelOfId(p.Id) is { } ch
                && DotNetCatalog.FallbackLifecycle.TryGetValue(ch, out var fb))
            {
                p = p with { SupportPhase = fb.Phase };
            }

            AddRow(DotNetRows, p, package, keep,
                DefaultDotNetSelected(p, package));
        }

        var vcPackages = VCppDetector.VCppPackages()
            .ToDictionary(k => k.ProductId, StringComparer.OrdinalIgnoreCase);
        foreach (var p in _vcDetected ?? [])
        {
            var pkg = p.Kind == RuntimeKind.VCpp ? vcPackages.GetValueOrDefault(p.Id) : null;
            AddRow(VcRows, p, pkg, keep,
                pkg is not null && p.Status == RuntimeDetectionStatus.NotInstalled);
        }

        foreach (var p in _dxDetected ?? [])
        {
            AddRow(DxRows, p, null, keep, false);
        }

        // DirectX End-User Runtimes 安装行:任一旧 DLL 缺失→未安装;全部发现→无法核实(文档红线)
        var dxPkg = DirectXDetector.DxdiagPackage();
        var anyMissing = (_dxDetected ?? []).Any(r => r.Status == RuntimeDetectionStatus.NotInstalled);
        var dxProduct = new RuntimeProduct
        {
            Id = dxPkg.ProductId,
            DisplayName = dxPkg.DisplayName,
            Version = "-",
            Kind = RuntimeKind.DirectXLegacy,
            Architecture = RuntimeArch.X64,
            Status = anyMissing ? RuntimeDetectionStatus.NotInstalled : RuntimeDetectionStatus.CannotVerify,
            Evidence = ["Microsoft Download Center (directx_redist.exe)"],
        };
        AddRow(DxRows, dxProduct, dxPkg, keep, false);
    }

    private void AddRow(
        ObservableCollection<RuntimeRow> target, RuntimeProduct product, RuntimePackage? package,
        HashSet<string>? keep, bool defaultSelected)
    {
        var row = new RuntimeRow(product, package)
        {
            Selected = keep is not null ? keep.Contains(product.Id) : defaultSelected && package is not null,
        };
        if (row.Selected)
        {
            _selectedIds.Add(product.Id);
        }

        row.PropertyChanged += (_, ev) =>
        {
            if (ev.PropertyName == nameof(RuntimeRow.Selected))
            {
                if (row.Selected)
                {
                    _selectedIds.Add(product.Id);
                }
                else
                {
                    _selectedIds.Remove(product.Id);
                }
            }
        };
        target.Add(row);
    }

    /// <summary>文档红线:仅 .NET 10 Desktop x64 默认勾选,其余一律不勾。</summary>
    private static bool DefaultDotNetSelected(RuntimeProduct p, RuntimePackage? pkg) =>
        pkg is not null
        && p.Id.Equals("dotnet-desktop-10.0-x64", StringComparison.OrdinalIgnoreCase)
        && p.Status is RuntimeDetectionStatus.NotInstalled or RuntimeDetectionStatus.UpdateAvailable;

    /// <summary>从稳定 Id(如 dotnet-desktop-10.0-x64)提取主版本线。</summary>
    private static string? ChannelOfId(string id)
    {
        foreach (var part in id.Split('-'))
        {
            var dot = part.IndexOf('.');
            if (dot > 0 && dot < part.Length - 1
                && part[..dot].All(char.IsDigit) && part[(dot + 1)..].All(char.IsDigit))
            {
                return part;
            }
        }

        return null;
    }

    // ---------- 安装 ----------

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task InstallSelectedAsync()
    {
        var selected = DotNetRows.Concat(VcRows).Concat(DxRows)
            .Where(r => r.Selected && r.Package is not null)
            .ToList();
        if (selected.Count == 0)
        {
            SetWarning(UiResources.T("rtNothingSelected"));
            return;
        }

        if (selected.Any(r => r.Product.Kind is RuntimeKind.DotNetRuntime or RuntimeKind.DotNetDesktop
                              or RuntimeKind.AspNetCore or RuntimeKind.DotNetSdk
                              && r.Product.SupportPhase == RuntimeSupportPhase.Eol))
        {
            if (!ConfirmDialog.Show(null, UiResources.T("rtEolTitle"), UiResources.T("rtEolConfirmOk"), true,
                    [new ConfirmDialog.Section("", UiResources.T("rtEolConfirm"), false)]))
            {
                return;
            }
        }

        var sections = selected.Select(r => new ConfirmDialog.Section(
            r.Product.DisplayName,
            $"{r.LatestText} · {r.ArchText} · {r.Package!.Url}", false)).ToList();
        if (selected.Any(r => r.Package!.Kind == RuntimeKind.DirectXLegacy))
        {
            sections.Add(new ConfirmDialog.Section("", UiResources.T("rtDxRiskNote"), false));
        }

        if (!ConfirmDialog.Show(null, UiResources.T("rtInstallTitle"), UiResources.T("rtInstallConfirm"), false,
                [.. sections]))
        {
            return;
        }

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
        CancelText = UiResources.T("rtCancel");
        var needsReboot = false;
        try
        {
            foreach (var row in selected)
            {
                if (cts.IsCancellationRequested)
                {
                    break;
                }

                var pkg = row.Package!;
                BusyText = string.Format(UiResources.T("rtInstalling"), row.Product.DisplayName);
                Percent = 0;
                Indeterminate = false;
                ProgressText = UiResources.T("rtStageDownload");

                var task = DownloadHub.Track(row.Product.DisplayName,
                    Path.GetFileName(new Uri(pkg.Url).LocalPath), "", cts.Cancel);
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
                    AddResult(row.Product.DisplayName, null, false, null,
                        $"{UiResources.T("rtNetFail")}: {ex.Message}");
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
                    AddResult(row.Product.DisplayName, null, false, null, TranslateError(error));
                    continue;
                }

                // 安装已开始:不再提供取消(不强杀正在运行的安装器)
                DownloadHub.Stage(task, DownloadState.Installing);
                task.CancelAction = null;
                CanCancel = false;
                CancelText = UiResources.T("rtWaitInstall");
                ProgressText = UiResources.T("rtStageInstall");
                var res = await Task.Run(() => _install.Install(pkg, packagePath, redetect: () => false));
                needsReboot |= res.RequiresReboot;
                if (res.ErrorCode is null)
                {
                    DownloadHub.Complete(task);
                }
                else
                {
                    DownloadHub.Fail(task, TranslateError(res.ErrorCode));
                }

                AddResult(row.Product.DisplayName, res.ExitCode, res.RequiresReboot, res.LogPath,
                    res.ErrorCode is null ? null : TranslateError(res.ErrorCode));
            }
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            CanCancel = false;
            ShowProgress = false;
            IsBusy = false;
        }

        await DetectAsync(force: true);
        if (needsReboot)
        {
            RebootPromptVisible = true;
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

    private void AddResult(string product, int? exitCode, bool reboot, string? logPath, string? errorText)
    {
        var success = errorText is null && RuntimeInstallService.IsSuccess(exitCode);
        Results.Insert(0, new ResultRow
        {
            ProductText = product,
            ExitText = exitCode?.ToString() ?? "-",
            StatusText = success ? UiResources.T("rtResultOk") : errorText ?? UiResources.T("rtResultFailed"),
            RebootText = reboot ? UiResources.T("rtRebootRequired") : "",
            LogPath = logPath ?? "",
            IsSuccess = success,
        });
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

    // ---------- 重启提示 ----------

    [RelayCommand]
    private void RebootNow()
    {
        if (!ConfirmDialog.Show(null, UiResources.T("rtRebootConfirmTitle"), UiResources.T("rtRebootConfirmOk"), true,
                [new ConfirmDialog.Section("", UiResources.T("rtRebootConfirmBody"), false)]))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("shutdown", "/r /t 5")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            RebootPromptVisible = false;
            Log.Information("用户确认立即重启(shutdown /r /t 5)");
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("rtRebootFailed")}: {ex.Message}");
            Log.Warning(ex, "发起重启失败");
        }
    }

    [RelayCommand]
    private void DismissReboot() => RebootPromptVisible = false;

    // ---------- 方式 A:本机工具 ----------

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task LaunchLocalToolAsync()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "exe (*.exe)|*.exe",
            Title = UiResources.T("rtToolPickTitle"),
        };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        var path = dlg.FileName;
        IsBusy = true;
        ShowProgress = true;
        Indeterminate = true;
        CanCancel = false;
        BusyText = UiResources.T("rtToolChecking");
        ProgressText = "";
        string sha;
        bool signed;
        string? subject;
        long size;
        try
        {
            sha = await HashUtil.Sha256FileAsync(path, CancellationToken.None);
            (signed, subject) = await Task.Run(() => AuthenticodeVerifier.Verify(path));
            size = new FileInfo(path).Length;
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("rtToolFailed")}: {ex.Message}");
            return;
        }
        finally
        {
            IsBusy = false;
            ShowProgress = false;
        }

        if (!ConfirmDialog.Show(null, UiResources.T("rtToolConfirmTitle"), UiResources.T("rtToolLaunchOk"), true,
                [
                    new ConfirmDialog.Section(UiResources.T("rtToolLblPath"), path, true),
                    new ConfirmDialog.Section(UiResources.T("rtToolLblPublisher"),
                        signed ? subject ?? UiResources.T("rtToolUnsigned") : UiResources.T("rtToolUnsigned"), false),
                    new ConfirmDialog.Section(UiResources.T("rtToolLblSha256"), sha, true),
                    new ConfirmDialog.Section(UiResources.T("rtToolLblSize"), VersionsViewModel.FormatBytes(size), false),
                ]))
        {
            return;
        }

        try
        {
            var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            if (p is null)
            {
                throw new InvalidOperationException("process start returned null");
            }

            SetWarning(string.Format(UiResources.T("rtToolStarted"), Path.GetFileName(path)));
            Log.Information("已启动本机工具:{Path}", path);
            _ = WaitForToolAsync(p);
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("rtToolFailed")}: {ex.Message}");
            Log.Warning(ex, "启动本机工具失败:{Path}", path);
        }
    }

    /// <summary>后台等待工具退出,完成后重新检测(命令启动即返回,不占用 Busy)。</summary>
    private async Task WaitForToolAsync(Process p)
    {
        try
        {
            await Task.Run(() => p.WaitForExit());
        }
        catch (Exception)
        {
            // 进程句柄异常时按已退出处理
        }

        SetWarning(string.Format(UiResources.T("rtToolExited"), Path.GetFileName(p.StartInfo.FileName)));
        await DetectAsync();
    }

    // ---------- 方式 B:自定义安装适配器 ----------

    private void LoadAdapters()
    {
        Adapters.Clear();
        foreach (var cfg in RuntimeAdapters.Load(_adapterFile))
        {
            Adapters.Add(new AdapterRow(cfg)
            {
                RunRequested = RunAdapterAsync,
                RemoveRequested = RemoveAdapter,
            });
        }

        _ = RefreshAdapterHashesAsync();
    }

    private async Task RefreshAdapterHashesAsync()
    {
        foreach (var row in Adapters)
        {
            row.HashOk = await Task.Run(() =>
                RuntimeAdapters.HashMatches(row.Cfg, path =>
                {
                    try
                    {
                        return HashUtil.Sha256FileAsync(path, CancellationToken.None)
                            .GetAwaiter().GetResult();
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                }));
        }
    }

    private void SaveAdapters()
    {
        try
        {
            RuntimeAdapters.Save(_adapterFile, Adapters.Select(a => a.Cfg).ToList());
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("rtAdapterSaveFailed")}: {ex.Message}");
            Log.Warning(ex, "保存适配器清单失败");
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task AddAdapterAsync()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "exe (*.exe)|*.exe",
            Title = UiResources.T("rtAdapterPickTitle"),
        };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        var path = dlg.FileName;
        var name = InputDialog.Show(null, UiResources.T("rtAdapterNameTitle"),
            UiResources.T("rtAdapterNamePrompt"), UiResources.T("rtAdapterAddOk"),
            Path.GetFileNameWithoutExtension(path));
        if (name is null)
        {
            return;
        }

        name = name.Trim();
        if (name.Length == 0)
        {
            name = Path.GetFileNameWithoutExtension(path);
        }

        string? sha = null;
        try
        {
            sha = await HashUtil.Sha256FileAsync(path, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "适配器哈希计算失败:{Path}", path);
        }

        var cfg = new RuntimeAdapterConfig
        {
            Id = Guid.NewGuid().ToString("N"),
            DisplayName = name,
            ExecutablePath = path,
            Sha256 = sha,
            Arguments = [],
            VerifiedBy = System.Environment.UserName,
        };
        Adapters.Add(new AdapterRow(cfg)
        {
            HashOk = sha is not null,
            RunRequested = RunAdapterAsync,
            RemoveRequested = RemoveAdapter,
        });
        SaveAdapters();
        Log.Information("已登记安装适配器:{Name} → {Path}", name, path);
    }

    private void RemoveAdapter(AdapterRow row)
    {
        if (!ConfirmDialog.Show(null, string.Format(UiResources.T("rtAdapterRemoveTitle"), row.Name),
                UiResources.T("rtAdapterRemoveOk"), true,
                [new ConfirmDialog.Section("", row.Path, true)]))
        {
            return;
        }

        Adapters.Remove(row);
        SaveAdapters();
        Log.Information("已移除安装适配器:{Name}", row.Name);
    }

    private async Task RunAdapterAsync(AdapterRow row)
    {
        if (IsBusy)
        {
            SetWarning(UiResources.T("rtBusyOther"));
            return;
        }

        var cfg = row.Cfg;
        if (!File.Exists(cfg.ExecutablePath))
        {
            row.HashOk = false;
            SetWarning(UiResources.T("rtAdapterMissing"));
            return;
        }

        string? sha = null;
        try
        {
            sha = await HashUtil.Sha256FileAsync(cfg.ExecutablePath, CancellationToken.None);
        }
        catch (Exception)
        {
            // 读不了哈希按不符处理,走人工确认
        }

        var matches = sha is not null
                      && !string.IsNullOrWhiteSpace(cfg.Sha256)
                      && string.Equals(sha.Trim(), cfg.Sha256!.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!matches)
        {
            if (!ConfirmDialog.Show(null, UiResources.T("rtAdapterHashTitle"), UiResources.T("rtAdapterReconfirmOk"), true,
                    [
                        new ConfirmDialog.Section(UiResources.T("rtToolLblPath"), cfg.ExecutablePath, true),
                        new ConfirmDialog.Section(UiResources.T("rtAdapterLblRecorded"), cfg.Sha256 ?? "-", true),
                        new ConfirmDialog.Section(UiResources.T("rtAdapterLblCurrent"), sha ?? "-", true),
                        new ConfirmDialog.Section("", UiResources.T("rtAdapterHashChanged"), false),
                    ]))
            {
                return;
            }

            row.Cfg = cfg with { Sha256 = sha };
            SaveAdapters();
        }

        row.HashOk = sha is not null
                     && !string.IsNullOrWhiteSpace(row.Cfg.Sha256)
                     && string.Equals((sha ?? "").Trim(), row.Cfg.Sha256!.Trim(), StringComparison.OrdinalIgnoreCase);

        IsBusy = true;
        ShowProgress = true;
        Indeterminate = true;
        CanCancel = false;
        CancelText = UiResources.T("rtWaitInstall");
        BusyText = string.Format(UiResources.T("rtAdapterRunning"), row.Name);
        ProgressText = UiResources.T("rtStageInstall");
        try
        {
            var logDir = Path.Combine(App.LogDirectory, "runtimes");
            Directory.CreateDirectory(logDir);
            var logPath = Path.Combine(logDir,
                $"adapter-{DateTime.Now:yyyyMMdd-HHmmss}-{Path.GetFileNameWithoutExtension(cfg.ExecutablePath)}.log");
            var args = row.Cfg.Arguments.Select(a => a.Replace("{log}", logPath)).ToList();
            var res = await Task.Run(() => _runner.Run(row.Cfg.ExecutablePath, args, RuntimeInstallService.InstallTimeoutMs));
            var exit = res.TimedOut ? null : res.ExitCode;
            var ok = exit is int code && row.Cfg.SuccessExitCodes.Contains(code);
            var reboot = exit is int c && row.Cfg.RequiresRebootExitCodes.Contains(c);
            Results.Insert(0, new ResultRow
            {
                ProductText = row.Name,
                ExitText = exit?.ToString() ?? "-",
                StatusText = ok
                    ? UiResources.T("rtResultOk")
                    : RuntimeInstallService.ExplainExitCode(exit) is { } err
                        ? TranslateError(err)
                        : UiResources.T("rtResultFailed"),
                RebootText = reboot ? UiResources.T("rtRebootRequired") : "",
                LogPath = logPath,
                IsSuccess = ok,
            });
            if (reboot)
            {
                RebootPromptVisible = true;
            }
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("rtAdapterFailed")}: {ex.Message}");
            Log.Warning(ex, "适配器运行失败:{Name}", row.Name);
        }
        finally
        {
            ShowProgress = false;
            IsBusy = false;
        }

        await DetectAsync();
    }
}

/// <summary>分区一行:检测产品 + 可选安装包(有包才可勾选安装)。</summary>
public sealed partial class RuntimeRow : ObservableObject
{
    public RuntimeRow(RuntimeProduct product, RuntimePackage? package)
    {
        Product = product;
        Package = package;
    }

    public RuntimeProduct Product { get; }
    public RuntimePackage? Package { get; }
    public string DisplayName => Product.DisplayName;
    public string ArchText => Product.Architecture == RuntimeArch.X64 ? "x64" : "x86";
    public string InstalledText => Product.InstalledVersion ?? "-";
    public string LatestText => Product.Version;
    public bool CanSelect => Package is not null;
    public string EvidenceText => string.Join("\n", Product.Evidence);
    public bool HasEvidence => Product.Evidence.Count > 0;

    public string KindText => UiResources.T(Product.Kind switch
    {
        RuntimeKind.DotNetDesktop => "rtKindDesktop",
        RuntimeKind.DotNetRuntime => "rtKindRuntime",
        RuntimeKind.AspNetCore => "rtKindAspNet",
        RuntimeKind.DotNetSdk => "rtKindSdk",
        RuntimeKind.VCpp => "rtKindVCpp",
        RuntimeKind.VCppLegacy => "rtKindVCppLegacy",
        _ => "rtKindDxLegacy",
    });

    public string PhaseText => UiResources.T(Product.SupportPhase switch
    {
        RuntimeSupportPhase.Supported => "rtPhaseSupported",
        RuntimeSupportPhase.Eol => "rtPhaseEol",
        _ => "rtPhaseUnknown",
    });

    public string StatusText => UiResources.T(Product.Status switch
    {
        RuntimeDetectionStatus.Installed => "rtStatusInstalled",
        RuntimeDetectionStatus.UpdateAvailable => "rtStatusUpdate",
        RuntimeDetectionStatus.NotInstalled => "rtStatusNotInstalled",
        RuntimeDetectionStatus.EndOfSupport => "rtStatusEol",
        _ => "rtStatusCannotVerify",
    });

    /// <summary>状态徽标配色类别:XAML 按此触发器取前景色。</summary>
    public string StatusKind => Product.Status switch
    {
        RuntimeDetectionStatus.Installed => "ok",
        RuntimeDetectionStatus.UpdateAvailable => "warn",
        RuntimeDetectionStatus.NotInstalled => "none",
        RuntimeDetectionStatus.EndOfSupport => "danger",
        _ => "warn",
    };

    [ObservableProperty]
    private bool _selected;
}

/// <summary>dxdiag 显卡信息行。</summary>
public sealed class GpuRow(string? name, string? driverVersion, string? driverDate, string? wddmVersion)
{
    public string NameText { get; } = string.IsNullOrWhiteSpace(name) ? "-" : name!;
    public string DriverText { get; } = string.IsNullOrWhiteSpace(driverVersion) ? "-" : driverVersion!;
    public string DriverDateText { get; } = string.IsNullOrWhiteSpace(driverDate) ? "-" : driverDate!;
    public string WddmText { get; } = string.IsNullOrWhiteSpace(wddmVersion) ? "-" : wddmVersion!;
}

/// <summary>安装结果行。</summary>
public sealed class ResultRow
{
    public required string ProductText { get; init; }
    public required string ExitText { get; init; }
    public required string StatusText { get; init; }
    public string RebootText { get; init; } = "";
    public bool HasReboot => RebootText.Length > 0;
    public string LogPath { get; init; } = "";
    public bool HasLog => LogPath.Length > 0;
    public bool IsSuccess { get; init; }
}

/// <summary>自定义安装适配器行(方式 B)。</summary>
public sealed partial class AdapterRow : ObservableObject
{
    public AdapterRow(RuntimeAdapterConfig cfg)
    {
        Cfg = cfg;
        Name = cfg.DisplayName;
        Path = cfg.ExecutablePath;
    }

    public RuntimeAdapterConfig Cfg { get; set; }
    public string Name { get; }
    public string Path { get; }

    /// <summary>null=未校验;true=哈希匹配;false=不符/文件缺失。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HashText))]
    private bool? _hashOk;

    public string HashText => UiResources.T(HashOk switch
    {
        true => "rtAdapterHashOk",
        false => "rtAdapterHashMismatch",
        _ => "rtPhaseUnknown",
    });

    public Func<AdapterRow, Task>? RunRequested { get; set; }
    public Action<AdapterRow>? RemoveRequested { get; set; }

    public void RefreshTexts() => OnPropertyChanged(nameof(HashText));

    [RelayCommand]
    private Task Run() => RunRequested?.Invoke(this) ?? Task.CompletedTask;

    [RelayCommand]
    private void Remove() => RemoveRequested?.Invoke(this);
}
