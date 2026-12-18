using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using EnvManager.App.ViewModels;
using EnvManager.Core.Install;

namespace EnvManager.App.Services;

public enum DownloadState
{
    Running,
    Verifying,
    Extracting,
    Installing,
    Done,
    Failed,
    Cancelled,
}

/// <summary>一次下载/安装任务的全局记录:任何模块发起的下载都登记到这里,
/// 切页不影响任务本身(下载跑在后台),「下载」页统一展示进度与结果。</summary>
public sealed partial class DownloadTask : ObservableObject
{
    public required string Tool { get; init; }
    public required string FileName { get; init; }
    /// <summary>安装包保存目录(下载开始即可知;运行库等场景下载完成后补写)。</summary>
    public string SaveDir { get; set; } = "";
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.Now;
    /// <summary>取消回调;null 表示该任务不支持中途取消(如已进入安装阶段)。</summary>
    public Action? CancelAction { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    [NotifyPropertyChangedFor(nameof(Percent))]
    [NotifyPropertyChangedFor(nameof(HasBar))]
    private long _bytesDone;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    [NotifyPropertyChangedFor(nameof(Percent))]
    [NotifyPropertyChangedFor(nameof(HasBar))]
    private long? _bytesTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedText))]
    private double? _speedBps;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(Severity))]
    [NotifyPropertyChangedFor(nameof(IsLive))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private DownloadState _state = DownloadState.Running;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private DateTimeOffset? _finishedAt;

    public bool IsLive => State is DownloadState.Running or DownloadState.Verifying
        or DownloadState.Extracting or DownloadState.Installing;
    public bool CanCancel => State == DownloadState.Running && CancelAction is not null;
    public bool HasBar => State == DownloadState.Running && BytesTotal is > 0;
    public double Percent => BytesTotal is > 0 and var t ? Math.Min(100, BytesDone * 100.0 / t) : 0;
    public string SizeText => BytesTotal is > 0 and var t
        ? $"{VersionsViewModel.FormatBytes(BytesDone)} / {VersionsViewModel.FormatBytes(t)}"
        : VersionsViewModel.FormatBytes(BytesDone);
    public string SpeedText => SpeedBps is > 0 and var s
        ? VersionsViewModel.FormatBytes((long)s) + "/s"
        : "";
    public string StateText => UiResources.T(State switch
    {
        DownloadState.Running => "dlStRunning",
        DownloadState.Verifying => "dlStVerifying",
        DownloadState.Extracting => "dlStExtracting",
        DownloadState.Installing => "dlStInstalling",
        DownloadState.Done => "dlStDone",
        DownloadState.Failed => "dlStFailed",
        _ => "dlStCancelled",
    });
    public string Severity => State switch
    {
        DownloadState.Done => "ok",
        DownloadState.Failed => "danger",
        DownloadState.Cancelled => "muted",
        _ => "warn",
    };
    public string TimeText => (FinishedAt ?? StartedAt).ToString("HH:mm:ss");
}

/// <summary>进程级下载任务登记表(UI 线程安全;集合本身只在 Dispatcher 上变更)。</summary>
public static class DownloadHub
{
    public static ObservableCollection<DownloadTask> Tasks { get; } = [];

    /// <summary>进行中任务数可能变化(侧栏「下载」角标用)。</summary>
    public static event Action? ActiveChanged;

    private static void RaiseActive()
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess())
        {
            ActiveChanged?.Invoke();
        }
        else
        {
            d.BeginInvoke(() => ActiveChanged?.Invoke());
        }
    }

    public static DownloadTask Track(string tool, string fileName, string saveDir, Action? cancel = null)
    {
        var t = new DownloadTask
        {
            Tool = tool,
            FileName = fileName,
            SaveDir = saveDir,
            CancelAction = cancel,
        };
        OnUi(() => Tasks.Insert(0, t));
        RaiseActive();
        return t;
    }

    public static void Progress(DownloadTask t, long done, long? total, double? speed) =>
        OnUi(() =>
        {
            t.BytesDone = done;
            t.BytesTotal = total;
            t.SpeedBps = speed;
        });

    public static void Stage(DownloadTask t, DownloadState s)
    {
        OnUi(() => t.State = s);
        RaiseActive();
    }

    public static void Complete(DownloadTask t)
    {
        OnUi(() =>
        {
            t.State = DownloadState.Done;
            t.CancelAction = null;
            t.FinishedAt = DateTimeOffset.Now;
        });
        RaiseActive();
    }

    public static void Fail(DownloadTask t, string error)
    {
        OnUi(() =>
        {
            t.State = DownloadState.Failed;
            t.Error = error;
            t.CancelAction = null;
            t.FinishedAt = DateTimeOffset.Now;
        });
        RaiseActive();
    }

    public static void Cancelled(DownloadTask t)
    {
        OnUi(() =>
        {
            t.State = DownloadState.Cancelled;
            t.CancelAction = null;
            t.FinishedAt = DateTimeOffset.Now;
        });
        RaiseActive();
    }
    /// <summary>清除已结束(完成/失败/取消)的任务记录,进行中的任务保留。</summary>
    public static void ClearFinished()
    {
        OnUi(() =>
        {
            for (var i = Tasks.Count - 1; i >= 0; i--)
            {
                if (!Tasks[i].IsLive)
                {
                    Tasks.RemoveAt(i);
                }
            }
        });
        RaiseActive();
    }

    /// <summary>ToolInstaller 的 InstallProgress → 任务状态(下载/校验/解压/安装/完成)。</summary>
    public static void ApplyInstallProgress(DownloadTask t, InstallProgress p)
    {
        switch (p.Stage)
        {
            case InstallStage.Downloading:
                Progress(t, p.BytesDone, p.BytesTotal, p.SpeedBps);
                break;
            case InstallStage.Verifying:
                Stage(t, DownloadState.Verifying);
                break;
            case InstallStage.Extracting:
                Stage(t, DownloadState.Extracting);
                break;
            case InstallStage.Finalizing:
                Stage(t, DownloadState.Installing);
                break;
        }
    }

    private static void OnUi(Action a)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess())
        {
            a();
        }
        else
        {
            d.BeginInvoke(a);
        }
    }
}
