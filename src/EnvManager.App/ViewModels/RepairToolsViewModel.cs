using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.Core.Install;
using EnvManager.Core.RuntimeStacks;
using EnvManager.Core.Settings;
using EnvManager.Windows;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>修复工具页:三个运行环境整合/修复工具按需下载(下载后缓存本地,离线复用)。
/// 微软常用运行库合集(Inno 静默)/ .NET 6.0.10 桌面运行时(微软官方直链)/ DirectX Repair 4.1(解压后拉起 GUI)。</summary>
public partial class RepairToolsViewModel : ObservableObject
{
    private static readonly HttpClient Http = CreateHttp();

    /// <summary>合集/DXRepair 自托管于本仓库 repair-tools Release;.NET6 走微软官方直链。</summary>
    private const string SelfHostBase =
        "https://github.com/Galaxy-Lyh/EnvManager/releases/download/repair-tools/";

    private const string PackSha256 = "08a98ea06f72877e146985e532b0663b62b34e7f549fd750c63bc20ae9423584";
    private const string Net6Sha256 = "2a8208f6b2ce42856e9876b0b050ee1c9900766e9eae0ca35691b2e90221d199";
    private const string DxSha256 = "4f1bcd43b0d41ab219313758d6f2316773772d8ef0340fb5a374141f4891de22";

    private readonly RuntimeInstallService _download;
    private readonly ProcessRunner _runner = new();
    private readonly string _toolDir;
    private readonly string _dxDir;
    private readonly string _markerFile;
    private readonly Dictionary<string, string> _markers;
    private CancellationTokenSource? _cts;

    public ObservableCollection<RepairToolCard> Tools { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(CancelAllCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _warning;

    [ObservableProperty]
    private string _busyText = "";

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private bool _indeterminate;

    [ObservableProperty]
    private string _progressText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelAllCommand))]
    private bool _canCancel;

    public bool IsIdle => !IsBusy;
    public bool HasWarning => !string.IsNullOrEmpty(Warning);
    public bool ShowProgress { get; private set; }

    public RepairToolsViewModel()
    {
        var commonData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData);
        _toolDir = Path.Combine(commonData, "EnvManager", "repair");
        _dxDir = Path.Combine(commonData, "EnvManager", "RepairTools", "DirectX_Repair");
        _markerFile = Path.Combine(App.SettingsDirectory, "repair-tools.json");
        _markers = LoadMarkers();

        var settings = SettingsStore.Load();
        var dl = settings.DownloadDirectory;
        var baseDir = string.IsNullOrWhiteSpace(dl)
            ? VersionsViewModel.DefaultDownloadFolder(commonData)
            : dl!;
        _download = new RuntimeInstallService(
            Http, _runner, AuthenticodeVerifier.Verify,
            Path.Combine(baseDir, "repair"), Path.Combine(App.LogDirectory, "repair"));

        UiResources.LanguageChanged += OnLanguageChanged;
        _ = RebuildCardsAsync();
    }

    private void OnLanguageChanged() => RebuildCards();

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) EnvManager/1.1");
        return c;
    }

    // ---------- 卡片构建 ----------

    private async Task RebuildCardsAsync()
    {
        var net6Installed = await Task.Run(() =>
        {
            var programFiles = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles);
            var ctx = new RuntimeDetectionContext
            {
                Fs = new FileSystemProbe(),
                Runner = _runner,
                DotnetRootX64 = Path.Combine(programFiles, "dotnet"),
                System32 = System.Environment.GetFolderPath(System.Environment.SpecialFolder.System),
            };
            return DotNetDetector.Detect(ctx).Any(p =>
                p.Kind == RuntimeKind.DotNetDesktop
                && (p.InstalledVersion ?? "").StartsWith("6.", StringComparison.Ordinal));
        });
        RebuildCards(net6Installed);
    }

    private void RebuildCards(bool? net6Installed = null)
    {
        var prev = Tools.ToDictionary(t => t.Id, t => t.Busy);
        Tools.Clear();

        Tools.Add(new RepairToolCard
        {
            Id = "pack",
            Name = "微软常用运行库合集 2022.06.21",
            Desc = UiResources.T("rpPackDesc"),
            Icon = "pack",
            FileName = "msvc-runtime-pack-2022.06.21.exe",
            StatusText = UiResources.T(_markers.ContainsKey("pack")
                ? "rpStatusDone" : File.Exists(Path.Combine(_toolDir, "msvc-runtime-pack-2022.06.21.exe"))
                    ? "rpStatusReady" : "rpStatusNone"),
            StatusKind = _markers.ContainsKey("pack") ? "ok" : "none",
            Detail = _markers.GetValueOrDefault("pack") ?? "",
            PrimaryText = UiResources.T(_markers.ContainsKey("pack") ? "rpReinstall"
                : File.Exists(Path.Combine(_toolDir, "msvc-runtime-pack-2022.06.21.exe"))
                    ? "rpInstallNow" : "rpDlInstall"),
            Busy = prev.GetValueOrDefault("pack"),
        });

        Tools.Add(new RepairToolCard
        {
            Id = "net6",
            Name = ".NET Desktop Runtime 6.0.10 (x64)",
            Desc = UiResources.T("rpNet6Desc"),
            Icon = "dotnet",
            FileName = "windowsdesktop-runtime-6.0.10-win-x64.exe",
            StatusText = UiResources.T(net6Installed == true ? "rpStatusInstalled" : "rpStatusMissing"),
            StatusKind = net6Installed == true ? "ok" : "none",
            PrimaryText = UiResources.T(net6Installed == true ? "rpReinstall"
                : File.Exists(Path.Combine(_toolDir, "windowsdesktop-runtime-6.0.10-win-x64.exe"))
                    ? "rpInstallNow" : "rpDlInstall"),
            Busy = prev.GetValueOrDefault("net6"),
        });

        Tools.Add(new RepairToolCard
        {
            Id = "dx",
            Name = "DirectX Repair 4.1 增强版",
            Desc = UiResources.T("rpDxDesc"),
            Icon = "dx",
            FileName = "DirectX-Repair-4.1-Enhanced.zip",
            StatusText = UiResources.T(DxReady() ? "rpStatusReady" : "rpStatusNone"),
            StatusKind = DxReady() ? "ok" : "none",
            PrimaryText = UiResources.T(DxReady() ? "rpLaunch" : "rpDlGet"),
            Busy = prev.GetValueOrDefault("dx"),
        });

        foreach (var t in Tools)
        {
            t.ExecuteRequested = ExecuteAsync;
        }
    }

    private bool DxReady() =>
        File.Exists(Path.Combine(_dxDir, "DirectX Repair.exe"));

    // ---------- 执行 ----------

    private async Task ExecuteAsync(RepairToolCard card)
    {
        if (IsBusy)
        {
            SetWarning(UiResources.T("rtBusyOther"));
            return;
        }

        var cts = new CancellationTokenSource();
        _cts = cts;
        IsBusy = true;
        ShowProgress = true;
        CanCancel = true;
        SetWarning(null);
        OnPropertyChanged(nameof(ShowProgress));
        card.Busy = true;
        var ok = false;
        try
        {
            switch (card.Id)
            {
                case "pack":
                    ok = await RunInstallerAsync(card, SelfHostBase + card.FileName, PackSha256,
                        ["/SILENT", "/NORESTART"], cts.Token, TimeSpan.FromMinutes(30));
                    if (ok)
                    {
                        _markers["pack"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                        SaveMarkers();
                    }

                    break;
                case "net6":
                    ok = await RunInstallerAsync(card,
                        "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/6.0.10/windowsdesktop-runtime-6.0.10-win-x64.exe",
                        Net6Sha256, ["/install", "/quiet", "/norestart"], cts.Token, TimeSpan.FromMinutes(20));
                    break;
                case "dx":
                    ok = await PrepareDxAsync(card, cts.Token);
                    if (ok && DxReady())
                    {
                        Process.Start(new ProcessStartInfo(Path.Combine(_dxDir, "DirectX Repair.exe"))
                        {
                            WorkingDirectory = _dxDir,
                            UseShellExecute = true,
                        });
                        SetWarning(UiResources.T("rpDxLaunched"));
                    }

                    break;
            }
        }
        catch (OperationCanceledException)
        {
            SetWarning(UiResources.T("rtCancelled"));
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("rpRunFail")}: {ex.Message}");
            Log.Warning(ex, "修复工具执行失败:{Tool}", card.Id);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            CanCancel = false;
            ShowProgress = false;
            IsBusy = false;
            card.Busy = false;
            OnPropertyChanged(nameof(ShowProgress));
        }

        if (ok)
        {
            await RebuildCardsAsync();
        }
        else
        {
            RebuildCards();
        }
    }

    /// <summary>下载(带哈希校验)→ 静默运行安装包。</summary>
    private async Task<bool> RunInstallerAsync(
        RepairToolCard card, string url, string sha256, string[] args, CancellationToken ct, TimeSpan runTimeout)
    {
        var pkg = new RuntimePackage
        {
            ProductId = "repair-" + card.Id,
            DisplayName = card.Name,
            Arch = RuntimeArch.X64,
            Kind = RuntimeKind.VCpp,
            Url = url,
            FileName = card.FileName,
        };

        var path = await DownloadVerifiedAsync(pkg, sha256, ct);
        if (path is null)
        {
            return false;
        }

        BusyText = string.Format(UiResources.T("rpInstalling"), card.Name);
        Indeterminate = true;
        ProgressText = UiResources.T("rpStageRun");
        var res = await Task.Run(() => _runner.Run(path, args, (int)runTimeout.TotalMilliseconds), ct);
        if (res.ExitCode is 0 or 3010)
        {
            SetWarning(string.Format(UiResources.T("rpRunOk"), card.Name));
            return true;
        }

        SetWarning(string.Format(UiResources.T("rpRunFailCode"), card.Name, res.ExitCode?.ToString() ?? "-"));
        return false;
    }

    /// <summary>DXRepair:下载 zip → 哈希校验 → 解压到 ProgramData 固定目录(覆盖旧版)。</summary>
    private async Task<bool> PrepareDxAsync(RepairToolCard card, CancellationToken ct)
    {
        if (DxReady())
        {
            return true;
        }

        var pkg = new RuntimePackage
        {
            ProductId = "repair-dx",
            DisplayName = card.Name,
            Arch = RuntimeArch.X64,
            Kind = RuntimeKind.VCpp,
            Url = SelfHostBase + card.FileName,
            FileName = card.FileName,
        };

        var zip = await DownloadVerifiedAsync(pkg, DxSha256, ct);
        if (zip is null)
        {
            return false;
        }

        BusyText = UiResources.T("rpExtracting");
        Indeterminate = true;
        ProgressText = "";
        await Task.Run(() =>
        {
            var temp = Path.Combine(Path.GetTempPath(), "em-dx-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                ToolInstaller.ExtractSafe(zip, temp);
                Directory.CreateDirectory(Path.GetDirectoryName(_dxDir)!);
                if (Directory.Exists(_dxDir))
                {
                    Directory.Delete(_dxDir, recursive: true);
                }

                Directory.Move(temp, _dxDir);
            }
            finally
            {
                if (Directory.Exists(temp))
                {
                    try
                    {
                        Directory.Delete(temp, recursive: true);
                    }
                    catch (Exception)
                    {
                        // 尽力清理
                    }
                }
            }
        }, ct);
        return DxReady();
    }

    /// <summary>下载(复用运行库安装的下载器:断点临时文件/限速换源)→ SHA256 钉定校验。</summary>
    private async Task<string?> DownloadVerifiedAsync(RuntimePackage pkg, string sha256, CancellationToken ct)
    {
        Directory.CreateDirectory(_toolDir);
        var cached = Path.Combine(_toolDir, pkg.FileName);
        if (File.Exists(cached) && await HashUtil.Sha256FileAsync(cached, ct) == sha256)
        {
            return cached;
        }

        BusyText = string.Format(UiResources.T("rpDownloading"), pkg.DisplayName);
        Indeterminate = false;
        Percent = 0;
        ProgressText = UiResources.T("rtStageDownload");
        var task = DownloadHub.Track(pkg.DisplayName, pkg.FileName, _toolDir, _cts!.Cancel);
        string path;
        try
        {
            var progress = new Progress<(long Done, long? Total, double? SpeedBps)>(p =>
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

                DownloadHub.Progress(task, p.Done, p.Total, p.SpeedBps);
            });
            // RuntimeInstallService 固定下载到其 DownloadDir,下完搬到 repair 目录
            path = await _download.DownloadAsync(pkg with { Url = pkg.Url }, progress, ct);
        }
        catch (OperationCanceledException)
        {
            DownloadHub.Cancelled(task);
            throw;
        }
        catch (Exception ex)
        {
            DownloadHub.Fail(task, ex.Message);
            SetWarning($"{UiResources.T("rtNetFail")}: {ex.Message}");
            return null;
        }

        task.SaveDir = _toolDir;
        var moved = Path.Combine(_toolDir, pkg.FileName);
        if (!string.Equals(path, moved, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(_toolDir);
            File.Move(path, moved, overwrite: true);
        }

        var actual = await HashUtil.Sha256FileAsync(moved, ct);
        if (!HashUtil.HexEquals(sha256, actual))
        {
            File.Delete(moved);
            DownloadHub.Fail(task, UiResources.T("rpHashFail"));
            SetWarning(UiResources.T("rpHashFail"));
            return null;
        }

        DownloadHub.Complete(task);
        return moved;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelAll()
    {
        _cts?.Cancel();
        ProgressText = UiResources.T("rtCancelling");
    }

    private void SetWarning(string? message)
    {
        Warning = message;
        OnPropertyChanged(nameof(HasWarning));
    }

    // ---------- 执行记录 ----------

    private static Dictionary<string, string> LoadMarkers()
    {
        try
        {
            var file = Path.Combine(App.SettingsDirectory, "repair-tools.json");
            return File.Exists(file)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? []
                : [];
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "读取修复工具记录失败");
            return [];
        }
    }

    private void SaveMarkers()
    {
        try
        {
            File.WriteAllText(_markerFile, JsonSerializer.Serialize(_markers));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "保存修复工具记录失败");
        }
    }
}

/// <summary>修复工具卡片。</summary>
public sealed partial class RepairToolCard : ObservableObject
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Desc { get; init; }

    /// <summary>图标风格:"pack" / "dotnet" / "dx"。</summary>
    public required string Icon { get; init; }

    public required string FileName { get; init; }
    public string StatusText { get; init; } = "";
    public string StatusKind { get; init; } = "none";
    public string Detail { get; init; } = "";
    public bool HasDetail => Detail.Length > 0;
    public string PrimaryText { get; init; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrimaryLabel))]
    [NotifyPropertyChangedFor(nameof(IsButtonEnabled))]
    private bool _busy;

    public string PrimaryLabel => Busy ? UiResources.T("rpBusy") : PrimaryText;
    public bool IsButtonEnabled => !Busy;

    public Func<RepairToolCard, Task>? ExecuteRequested { get; set; }

    [RelayCommand]
    private Task Execute() => ExecuteRequested?.Invoke(this) ?? Task.CompletedTask;
}
