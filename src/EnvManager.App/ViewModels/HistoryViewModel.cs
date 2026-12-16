using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.App.Views;
using EnvManager.Core.Environment;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>历史页(第 9 步):展示写入事务,支持查看差异与撤销。</summary>
public partial class HistoryViewModel : ObservableObject
{
    private readonly EnvTransactionRunner _runner;
    private readonly string? _snapshotDir;

    public ObservableCollection<HistoryItem> Items { get; } = [];

    [ObservableProperty]
    private string? _warning;

    public HistoryViewModel(EnvTransactionRunner runner, string? snapshotDir = null)
    {
        _runner = runner;
        _snapshotDir = snapshotDir;
        UiResources.LanguageChanged += Load;
        Load();
    }

    public bool HasWarning => !string.IsNullOrEmpty(Warning);
    public bool HasItems => Items.Count > 0;

    [RelayCommand]
    private void Refresh() => Load();

    /// <summary>12.2-6:打开快照所在目录(有权限时)。</summary>
    [RelayCommand]
    private void OpenSnapshots()
    {
        if (string.IsNullOrEmpty(_snapshotDir))
        {
            return;
        }

        try
        {
            System.IO.Directory.CreateDirectory(_snapshotDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _snapshotDir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Warning = $"{UiResources.T("hsOpenSnapshotsFailed")}: {ex.Message}";
            OnPropertyChanged(nameof(HasWarning));
        }
    }

    private void Load()
    {
        Warning = null;
        Items.Clear();
        try
        {
            foreach (var tx in _runner.Store.LoadAll())
            {
                Items.Add(new HistoryItem(_runner, tx, Load));
            }
        }
        catch (Exception ex)
        {
            Warning = $"{UiResources.T("hsLoadFailed")}: {ex.Message}";
            Log.Error(ex, "加载事务历史失败");
        }

        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(HasItems));
    }
}

/// <summary>一条事务的显示包装。撤销前后都会实时复查冲突。</summary>
public sealed partial class HistoryItem : ObservableObject
{
    private readonly EnvTransactionRunner _runner;
    private readonly Action _reload;

    public HistoryItem(EnvTransactionRunner runner, EnvTransaction tx, Action reload)
    {
        _runner = runner;
        _reload = reload;
        Tx = tx;
        var conflicts = runner.FindUndoConflicts(tx);
        CanUndo = conflicts.Count == 0;
        BlockedText = CanUndo
            ? null
            : string.Format(UiResources.T("hsNotUndoable"), string.Join(", ", conflicts));
    }

    public EnvTransaction Tx { get; }

    public bool IsUndoTx => Tx.UndoOf is not null;

    public string TitleText => IsUndoTx
        ? $"{UiResources.T("hsUndoPrefix")} · {Tx.Title}"
        : Tx.Title;

    public string TimeText => Tx.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    public string ScopeText => UiResources.T(Tx.Scope == EnvVarScope.User ? "vbUser" : "vbSystem");

    public IReadOnlyList<string> ChangeLines => Tx.Changes.Select(c => $"{c.Name}: {Side(c, c.Old)} → {Side(c, c.New)}").ToList();

    public bool CanUndo { get; private set; }
    public string? BlockedText { get; private set; }

    private static string Side(EnvChange c, EnvVarSnapshot? s)
    {
        if (s is null)
        {
            return UiResources.T(c.New is null ? "vbDeletedMark" : "vbNoneShort");
        }

        if (EnvVarSecurity.IsSensitiveName(c.Name))
        {
            return "●●●●●●";
        }

        var one = s.Value.Replace("\r", " ").Replace("\n", " ");
        return one.Length > 90 ? one[..90] + "…" : one;
    }

    [RelayCommand]
    private void Undo()
    {
        var conflicts = _runner.FindUndoConflicts(Tx);
        if (conflicts.Count > 0)
        {
            CanUndo = false;
            BlockedText = string.Format(UiResources.T("hsNotUndoable"), string.Join(", ", conflicts));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(BlockedText));
            return;
        }

        var sections = Tx.Changes
            .Select(c => new ConfirmDialog.Section(c.Name, $"{Side(c, c.New)} → {Side(c, c.Old)}", true))
            .ToArray();

        if (!ConfirmDialog.Show(null, $"{UiResources.T("hsUndoPrefix")} · {Tx.Title}",
                UiResources.T("hsUndoConfirm"), false, sections))
        {
            return;
        }

        try
        {
            _runner.Undo(Tx);
            Log.Information("已撤销事务:{Title}", Tx.Title);
            _reload();
        }
        catch (EnvConflictException cf)
        {
            CanUndo = false;
            BlockedText = string.Format(UiResources.T("hsNotUndoable"), cf.Change.Name);
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(BlockedText));
            Log.Warning("撤销被阻止,检测到外部修改:{Name}", cf.Change.Name);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "撤销事务失败:{Title}", Tx.Title);
        }
    }
}
