using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.App.Views;
using EnvManager.Core.Environment;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>Path 页:体检(第 11 步)+ 草稿编辑(第 12 步)+ 差异保存/撤销(第 13 步)+ 智能清理/原始文本/命令优先级(第 14 步)。</summary>
public partial class PathViewModel : ObservableObject
{
    private readonly InteractiveUserResult _user;
    private readonly IEnvironmentRepository _repository;
    private readonly EnvTransactionRunner _runner;

    private Dictionary<string, string?> _vars = new(StringComparer.OrdinalIgnoreCase);
    private EnvVarEntry? _userPath;
    private EnvVarEntry? _systemPath;

    /// <summary>null 表示无草稿(直接显示注册表内容)。草稿按作用域独立,切换不丢失。</summary>
    private List<string>? _draftUser;
    private List<string>? _draftSystem;
    private List<string> _origUser = [];
    private List<string> _origSystem = [];
    private IReadOnlyList<PathDiagnosis> _last = [];

    public ObservableCollection<PathRow> SystemRows { get; } = [];
    public ObservableCollection<PathRow> UserRows { get; } = [];

    [ObservableProperty]
    private string? _warning;

    [ObservableProperty]
    private bool _analyzing;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private bool _issuesOnly;

    [ObservableProperty]
    private string _newUserEntry = "";

    [ObservableProperty]
    private string _newSystemEntry = "";

    /// <summary>系统 PATH 中缺失的标准目录(注册表模板原文),用于顶部警告条与一键恢复。</summary>
    [ObservableProperty]
    private List<string> _missingSystemDirs = [];

    public bool HasSystemPathWarning => MissingSystemDirs.Count > 0;
    public string SystemPathWarningText =>
        string.Format(UiResources.T("ptSysPathMissing"), string.Join(", ", MissingSystemDirs));

    // ---------- 第 14 步:原始多行文本编辑 ----------

    [ObservableProperty]
    private bool _rawEditingSystem;

    [ObservableProperty]
    private bool _rawEditingUser;

    [ObservableProperty]
    private string _rawTextSystem = "";

    [ObservableProperty]
    private string _rawTextUser = "";

    // ---------- 第 14 步:命令优先级分析 ----------

    public ObservableCollection<CommandHitRow> CommandHits { get; } = [];

    [ObservableProperty]
    private string _commandName = "";

    [ObservableProperty]
    private bool _commandChecked;

    [ObservableProperty]
    private string _commandSummary = "";

    [ObservableProperty]
    private string? _commandManagerWarning;

    private string? _lastCmd;

    public PathViewModel(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        _user = user;
        _repository = repository;
        _runner = runner;
        UiResources.LanguageChanged += async () =>
        {
            await ReloadAsync();
            if (CommandChecked && _lastCmd is not null)
            {
                await ResolveCommandAsync();
            }
        };
        _ = ReloadAsync();
    }

    public bool HasWarning => !string.IsNullOrEmpty(Warning);
    public bool HasDraft => _draftUser is not null || _draftSystem is not null;
    public bool HasUserDraft => _draftUser is not null;
    public bool HasSystemDraft => _draftSystem is not null;
    public bool UserUsable => _user.Success && _user.Sid is not null;

    partial void OnSearchTextChanged(string value) => Rebuild();
    partial void OnIssuesOnlyChanged(bool value) => Rebuild();

    private async Task ReloadAsync()
    {
        Warning = null;
        Analyzing = true;
        MissingSystemDirs = [];
        OnPropertyChanged(nameof(HasSystemPathWarning));
        // 重新加载后草稿会同步为最新注册表内容,原始文本编辑态一并退出
        RawEditingSystem = false;
        RawEditingUser = false;
        try
        {
            var entries = new List<EnvVarEntry>();
            if (UserUsable)
            {
                entries.AddRange(await Task.Run(() => _repository.ReadUserVariables(_user.Sid)));
            }

            entries.AddRange(await Task.Run(_repository.ReadSystemVariables));

            _vars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries)
            {
                _vars[e.Name] = e.RawValue;
            }

            _systemPath = entries.FirstOrDefault(e => e.Scope == EnvVarScope.System
                && e.Name.Equals("Path", StringComparison.OrdinalIgnoreCase));
            _userPath = entries.FirstOrDefault(e => e.Scope == EnvVarScope.User
                && e.Name.Equals("Path", StringComparison.OrdinalIgnoreCase));

            _origSystem = PathParser.Split(_systemPath?.RawValue);
            _origUser = PathParser.Split(_userPath?.RawValue);

            var varsForLookup = _vars;
            MissingSystemDirs = await Task.Run(() => PathAnalyzer.MissingSystemStandardDirs(
                _origSystem, name => varsForLookup.GetValueOrDefault(name), SafeDirExists));
            OnPropertyChanged(nameof(HasSystemPathWarning));
            OnPropertyChanged(nameof(SystemPathWarningText));

            // 重新加载时草稿同步重置为最新注册表内容(保留“已开启草稿”状态)
            if (_draftSystem is not null)
            {
                _draftSystem = [.. _origSystem];
            }

            if (_draftUser is not null)
            {
                _draftUser = [.. _origUser];
            }
        }
        catch (Exception ex)
        {
            Warning = $"{UiResources.T("ptLoadFailed")}: {ex.Message}";
            Log.Error(ex, "读取 PATH 失败");
        }

        Analyzing = false;
        await AnalyzeAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => ReloadAsync();

    private async Task AnalyzeAsync()
    {
        var sys = _draftSystem ?? _origSystem;
        var usr = _draftUser ?? _origUser;
        var lookup = (Func<string, string?>)(name => _vars.GetValueOrDefault(name));
        var diagnostics = await Task.Run(() => PathAnalyzer.Analyze(sys, usr, lookup, CheckExists));
        _last = diagnostics;
        Rebuild();
    }

    /// <summary>存在性检查带 1.5s 超时:网络盘等标记“无法验证”,不卡界面。</summary>
    private static bool? CheckExists(string path)
    {
        try
        {
            var t = Task.Run(() => Directory.Exists(path) || File.Exists(path));
            return t.Wait(1500) ? t.Result : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Rebuild()
    {
        var term = SearchText.Trim();
        SystemRows.Clear();
        UserRows.Clear();
        foreach (var d in _last)
        {
            var match = term.Length == 0
                || d.Raw.Contains(term, StringComparison.OrdinalIgnoreCase)
                || d.Expanded.Contains(term, StringComparison.OrdinalIgnoreCase);
            if (!match || (IssuesOnly && d.Issue != PathIssue.Ok))
            {
                continue;
            }

            var row = new PathRow(d);
            row.DeleteRequested = () => RemoveAt(d.Scope, row.Index);
            row.MoveRequested = delta => Move(d.Scope, row.Index, delta);
            row.CommitEdit = text => { EditAt(d.Scope, row.Index, text); return Task.CompletedTask; };
            (d.Scope == EnvVarScope.System ? SystemRows : UserRows).Add(row);
        }

        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(HasDraft));
        OnPropertyChanged(nameof(HasUserDraft));
        OnPropertyChanged(nameof(HasSystemDraft));
    }

    // ---------- 第 12 步:草稿编辑(全部先留在内存) ----------

    private List<string>? DraftOf(EnvVarScope scope) =>
        scope == EnvVarScope.User ? _draftUser : _draftSystem;

    private void EnsureDraft(EnvVarScope scope)
    {
        if (scope == EnvVarScope.User)
        {
            _draftUser ??= [.. _origUser];
        }
        else
        {
            _draftSystem ??= [.. _origSystem];
        }
    }

    private void AfterDraftChange() => _ = AnalyzeAsync();

    [RelayCommand]
    private void AddUserEntry()
    {
        if (AddEntry(EnvVarScope.User, NewUserEntry))
        {
            NewUserEntry = "";
        }
    }

    [RelayCommand]
    private void AddSystemEntry()
    {
        if (AddEntry(EnvVarScope.System, NewSystemEntry))
        {
            NewSystemEntry = "";
        }
    }

    private bool AddEntry(EnvVarScope scope, string input)
    {
        var v = input.Trim();
        if (v.Length == 0)
        {
            return false;
        }

        if (v.Contains(';'))
        {
            Warning = UiResources.T("ptErrSemicolon");
            OnPropertyChanged(nameof(HasWarning));
            return false;
        }

        EnsureDraft(scope);
        DraftOf(scope)!.Add(v);
        AfterDraftChange();
        return true;
    }

    private void RemoveAt(EnvVarScope scope, int index)
    {
        EnsureDraft(scope);
        var list = DraftOf(scope)!;
        if (index >= 0 && index < list.Count)
        {
            list.RemoveAt(index);
            AfterDraftChange();
        }
    }

    private void Move(EnvVarScope scope, int index, int delta)
    {
        EnsureDraft(scope);
        var list = DraftOf(scope)!;
        var j = index + delta;
        if (j < 0 || j >= list.Count)
        {
            return;
        }

        (list[index], list[j]) = (list[j], list[index]);
        AfterDraftChange();
    }

    private void EditAt(EnvVarScope scope, int index, string text)
    {
        EnsureDraft(scope);
        var list = DraftOf(scope)!;
        if (index >= 0 && index < list.Count)
        {
            list[index] = text;
            AfterDraftChange();
        }
    }

    [RelayCommand]
    private void DeleteSelected(string? scopeFlag)
    {
        var scope = ParseScope(scopeFlag);
        var rows = scope == EnvVarScope.User ? UserRows : SystemRows;
        var indices = rows.Where(r => r.IsSelected).Select(r => r.Index).OrderByDescending(x => x).ToList();
        if (indices.Count == 0)
        {
            return;
        }

        EnsureDraft(scope);
        var list = DraftOf(scope)!;
        foreach (var i in indices)
        {
            if (i < list.Count)
            {
                list.RemoveAt(i);
            }
        }

        AfterDraftChange();
    }

    [RelayCommand]
    private void Reorder(EnvVarScope scope)
    {
        // 拖拽后由视图层调用:把当前显示顺序写回草稿
        var rows = scope == EnvVarScope.User ? UserRows : SystemRows;
        var visible = rows.Select(r => r.Raw).ToList();
        if (visible.Count == 0 || visible.Count != (scope == EnvVarScope.User ? _origUser : _origSystem).Count)
        {
            return; // 筛选状态下不做整表重排
        }

        EnsureDraft(scope);
        var target = scope == EnvVarScope.User ? _draftUser! : _draftSystem!;
        target.Clear();
        target.AddRange(visible);
        AfterDraftChange();
    }

    [RelayCommand]
    private void DiscardDraft()
    {
        _draftUser = null;
        _draftSystem = null;
        _ = AnalyzeAsync();
    }

    // ---------- 第 13 步:差异预览 + 一次事务保存 ----------

    [RelayCommand]
    private async Task SaveDraftAsync()
    {
        var changes = new List<EnvChange>();
        var diffLines = new List<string>();

        void BuildDiff(EnvVarScope scope, List<string> orig, List<string>? draft, EnvVarEntry? baseline)
        {
            if (draft is null || draft.SequenceEqual(orig))
            {
                return;
            }

            changes.Add(new EnvChange
            {
                Scope = scope,
                Name = "Path",
                Old = baseline is null ? null : new EnvVarSnapshot(baseline.Kind, baseline.RawValue),
                New = new EnvVarSnapshot(baseline?.Kind ?? EnvVarKind.ExpandString, PathParser.Join(draft)),
            });

            diffLines.Add($"--- {UiResources.T(scope == EnvVarScope.User ? "vbUser" : "vbSystem")} PATH ---");
            foreach (var gone in orig.Except(draft, StringComparer.Ordinal))
            {
                diffLines.Add($"-  {gone}");
            }

            foreach (var added in draft.Except(orig, StringComparer.Ordinal))
            {
                diffLines.Add($"+  {added}");
            }

            if (SequenceMoved(orig, draft))
            {
                diffLines.Add(UiResources.T("ptDiffMoved"));
            }
        }

        BuildDiff(EnvVarScope.System, _origSystem, _draftSystem, _systemPath);
        BuildDiff(EnvVarScope.User, _origUser, _draftUser, _userPath);

        if (changes.Count == 0)
        {
            return;
        }

        var sections = diffLines.Select(l => new ConfirmDialog.Section("", l, true)).ToArray();
        if (!ConfirmDialog.Show(null, UiResources.T("ptSaveConfirmTitle"), UiResources.T("ptSaveConfirm"), false, sections))
        {
            return;
        }

        try
        {
            _runner.Execute(UiResources.T("ptTxSave"), changes);
            Log.Information("已保存 PATH 草稿,涉及 {Count} 个作用域", changes.Count);
            await ReloadAsync();
        }
        catch (EnvConflictException cf)
        {
            Warning = UiResources.T("ptConflict");
            OnPropertyChanged(nameof(HasWarning));
            Log.Warning("PATH 保存被外部修改阻断:{Name}", cf.Change.Name);
        }
        catch (Exception ex)
        {
            Warning = $"{UiResources.T("ptSaveFailed")}: {EnvErrorText.For(ex)}";
            OnPropertyChanged(nameof(HasWarning));
            Log.Error(ex, "PATH 保存失败");
        }
    }

    private static bool SequenceMoved(List<string> a, List<string> b)
    {
        var common = a.Where(x => b.Contains(x, StringComparer.Ordinal)).ToList();
        var inBOrder = b.Where(x => a.Contains(x, StringComparer.Ordinal)).ToList();
        return !common.SequenceEqual(inBOrder);
    }

    // ---------- 第 14 步 a:智能清理建议 ----------

    [RelayCommand]
    private void SuggestClean()
    {
        var suggestions = PathCleaner.Suggest(_last);
        if (suggestions.Count == 0)
        {
            Warning = UiResources.T("ptCleanNone");
            OnPropertyChanged(nameof(HasWarning));
            return;
        }

        var chosen = CleanSuggestDialog.Show(null, suggestions);
        if (chosen is null || chosen.Count == 0)
        {
            return;
        }

        // 索引基于当前体检时的列表;按作用域分组、下标从大到小删除,避免位移失效
        foreach (var grp in chosen.GroupBy(s => s.Scope))
        {
            EnsureDraft(grp.Key);
            var list = DraftOf(grp.Key)!;
            foreach (var idx in grp.Select(s => s.Index).Distinct().OrderByDescending(x => x))
            {
                if (idx >= 0 && idx < list.Count)
                {
                    list.RemoveAt(idx);
                }
            }
        }

        Log.Information("智能清理:建议移除 {Count} 个 PATH 条目(已加入草稿)", chosen.Count);
        AfterDraftChange();
    }

    // ---------- 第 14 步 b:原始多行文本编辑(一行一条目,校验通过才落到草稿) ----------

    // XAML CommandParameter 只能传字符串,统一在此解析为作用域
    private static EnvVarScope ParseScope(string? flag) =>
        string.Equals(flag, "User", StringComparison.OrdinalIgnoreCase) ? EnvVarScope.User : EnvVarScope.System;

    [RelayCommand]
    private void BeginRawEdit(string? scopeFlag)
    {
        var scope = ParseScope(scopeFlag);
        var list = (scope == EnvVarScope.User ? _draftUser : _draftSystem)
            ?? (scope == EnvVarScope.User ? _origUser : _origSystem);
        var text = string.Join(Environment.NewLine, list);
        if (scope == EnvVarScope.User)
        {
            RawTextUser = text;
            RawEditingUser = true;
        }
        else
        {
            RawTextSystem = text;
            RawEditingSystem = true;
        }
    }

    [RelayCommand]
    private void CancelRawEdit(string? scopeFlag)
    {
        if (ParseScope(scopeFlag) == EnvVarScope.User)
        {
            RawEditingUser = false;
        }
        else
        {
            RawEditingSystem = false;
        }
    }

    [RelayCommand]
    private void ApplyRawEdit(string? scopeFlag)
    {
        var scope = ParseScope(scopeFlag);
        var text = scope == EnvVarScope.User ? RawTextUser : RawTextSystem;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0)
        {
            lines = lines[..^1]; // 允许末尾换行
        }

        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(';'))
            {
                SetWarning(string.Format(UiResources.T("ptErrRawSemicolon"), i + 1));
                return;
            }

            if (lines[i].Trim().Length == 0)
            {
                SetWarning(string.Format(UiResources.T("ptErrRawBlankLine"), i + 1));
                return;
            }
        }

        if (scope == EnvVarScope.User)
        {
            _draftUser = [.. lines];
            RawEditingUser = false;
        }
        else
        {
            _draftSystem = [.. lines];
            RawEditingSystem = false;
        }

        AfterDraftChange();
    }

    private void SetWarning(string message)
    {
        Warning = message;
        OnPropertyChanged(nameof(HasWarning));
    }

    // ---------- 第 14 步 c:命令优先级分析 ----------

    [RelayCommand]
    private async Task ResolveCommandAsync()
    {
        var cmd = CommandName.Trim();
        if (cmd.Length == 0)
        {
            return;
        }

        var sys = _draftSystem ?? _origSystem;
        var usr = _draftUser ?? _origUser;
        var lookup = (Func<string, string?>)(name => _vars.GetValueOrDefault(name));
        try
        {
            var res = await Task.Run(() => CommandResolver.Resolve(cmd, sys, usr, lookup, SafeFileExists));
            var managers = await Task.Run(() => CommandResolver.DetectManagers(lookup, SafeFileExists));

            _lastCmd = cmd;
            CommandHits.Clear();
            var winner = res.Hits.Count > 0 ? res.Hits[0] : null;
            foreach (var h in res.Hits)
            {
                CommandHits.Add(new CommandHitRow(h, ReferenceEquals(h, winner)));
            }

            CommandSummary = res.Hits.Count == 0
                ? string.Format(UiResources.T("ptCmdNotFound"), res.Command)
                : string.Format(UiResources.T("ptCmdSummary"), res.Hits.Count);
            CommandManagerWarning = managers.Count == 0
                ? null
                : string.Format(UiResources.T("ptCmdManagerWarn"),
                    string.Join(", ", managers.Select(m => m.Name)),
                    string.Join("; ", managers.Select(m => m.Evidence)));
            CommandChecked = true;
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("ptCmdFailed")}: {ex.Message}");
            Log.Error(ex, "命令优先级分析失败:{Cmd}", cmd);
        }
    }

    /// <summary>一键把缺失的 Windows 标准目录插到系统 PATH 草稿最前,再走既有差异确认+事务保存(可撤销)。</summary>
    [RelayCommand]
    private async Task RestoreSystemDirsAsync()
    {
        if (MissingSystemDirs.Count == 0)
        {
            return;
        }

        EnsureDraft(EnvVarScope.System);
        _draftSystem!.InsertRange(0, MissingSystemDirs);
        AfterDraftChange();
        Log.Information("恢复系统 PATH 标准目录:{Dirs}", string.Join(", ", MissingSystemDirs));
        await SaveDraftAsync();
    }

    /// <summary>目录存在性检查带 1.5s 超时,网络/异常按不存在处理。</summary>
    private static bool SafeDirExists(string path)
    {
        try
        {
            var t = Task.Run(() => Directory.Exists(path));
            return t.Wait(1500) && t.Result;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>文件存在性检查带 1s 超时,网络盘卡住时按不存在处理,不阻塞界面。</summary>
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

/// <summary>命令命中行(实际执行 / 被遮蔽)。</summary>
public sealed class CommandHitRow
{
    public CommandHitRow(CommandHit hit, bool isWinner)
    {
        Hit = hit;
        IsWinner = isWinner;
    }

    public CommandHit Hit { get; }
    public bool IsWinner { get; }
    public string ScopeText => UiResources.T(Hit.Scope == EnvVarScope.User ? "vbUser" : "vbSystem");
    public int Index => Hit.Index;
    public string FilePath => Hit.FilePath;
    public string StatusText => UiResources.T(IsWinner ? "ptCmdHit" : "ptCmdShadowed");
}

/// <summary>PATH 行显示模型(含行内编辑/删除/移动的命令回调)。</summary>
public sealed partial class PathRow : ObservableObject
{
    public PathRow(PathDiagnosis d)
    {
        Scope = d.Scope;
        Index = d.Index;
        Raw = d.Raw;
        Expanded = d.Expanded;
        Issue = d.Issue;
    }

    public EnvVarScope Scope { get; }
    public int Index { get; }
    public string Raw { get; }
    public string Expanded { get; }
    public PathIssue Issue { get; }
    public bool IsOk => Issue == PathIssue.Ok;

    public Action? DeleteRequested { get; set; }
    public Func<string, Task>? CommitEdit { get; set; }
    public Action<int>? MoveRequested { get; set; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    [NotifyPropertyChangedFor(nameof(IsDisplay))]
    private bool _editMode;

    public bool IsEditing => EditMode;
    public bool IsDisplay => !EditMode;

    public string EditBuffer { get; set; } = "";

    public string IssueText => UiResources.T(Issue switch
    {
        PathIssue.Ok => "ptOk",
        PathIssue.Blank => "ptIssueBlank",
        PathIssue.Unresolved => "ptIssueUnresolved",
        PathIssue.Cycle => "ptIssueCycle",
        PathIssue.Relative => "ptIssueRelative",
        PathIssue.Missing => "ptIssueMissing",
        PathIssue.Duplicate => "ptIssueDup",
        PathIssue.Quoted => "ptIssueQuoted",
        _ => "ptIssueUncertain",
    });

    public string Severity => Issue switch
    {
        PathIssue.Ok => "ok",
        PathIssue.Missing or PathIssue.Duplicate => "danger",
        _ => "warn",
    };

    [RelayCommand]
    private void BeginEdit()
    {
        EditBuffer = Raw;
        EditMode = true;
    }

    [RelayCommand]
    private void Commit()
    {
        if (!EditMode)
        {
            return;
        }

        EditMode = false;
        CommitEdit?.Invoke(EditBuffer);
    }

    [RelayCommand]
    private void CancelEdit() => EditMode = false;

    [RelayCommand]
    private void Delete() => DeleteRequested?.Invoke();

    [RelayCommand]
    private void MoveUp() => MoveRequested?.Invoke(-1);

    [RelayCommand]
    private void MoveDown() => MoveRequested?.Invoke(1);
}
