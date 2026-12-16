using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.App.Views;
using EnvManager.Core.Environment;
using EnvManager.Core.Settings;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>变量页:只读显示注册表环境变量,支持搜索、作用域筛选、敏感值掩码与复制。</summary>
public partial class VariablesViewModel : ObservableObject
{
    private readonly InteractiveUserResult _user;
    private readonly IEnvironmentRepository _repository;
    private readonly EnvTransactionRunner _runner;
    private List<EnvVarRow> _all = [];
    private HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前筛选结果对应的行。</summary>
    public ObservableCollection<EnvVarRow> Rows { get; } = [];

    [ObservableProperty]
    private string? _warning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllFilter))]
    [NotifyPropertyChangedFor(nameof(IsUserFilter))]
    [NotifyPropertyChangedFor(nameof(IsSystemFilter))]
    private string _scopeFilter = "all";

    [ObservableProperty]
    private string _searchText = "";

    /// <summary>第 20 步:仅显示收藏变量。</summary>
    [ObservableProperty]
    private bool _favoritesOnly;

    public VariablesViewModel(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        _user = user;
        _repository = repository;
        _runner = runner;
        UiResources.LanguageChanged += Load;
        Load();
    }

    public bool HasWarning => !string.IsNullOrEmpty(Warning);
    public bool IsAllFilter => ScopeFilter == "all";
    public bool IsUserFilter => ScopeFilter == "user";
    public bool IsSystemFilter => ScopeFilter == "system";

    public string CountText
    {
        get
        {
            int user = _all.Count(r => r.IsUser);
            int sys = _all.Count - user;
            var baseText = string.Format(UiResources.T("vbCount"), _all.Count, user, sys);
            return Rows.Count == _all.Count
                ? baseText
                : $"{baseText} · {string.Format(UiResources.T("vbFiltered"), Rows.Count)}";
        }
    }

    [RelayCommand]
    private void Refresh() => Load();

    [RelayCommand]
    private void SetScopeFilter(string? scope)
    {
        ScopeFilter = scope is "user" or "system" ? scope : "all";
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnFavoritesOnlyChanged(bool value) => ApplyFilter();

    // ---------- 第 20 步:变量收藏(持久化到 settings.json) ----------

    [RelayCommand]
    private void ToggleFavorite(EnvVarRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (!_favorites.Remove(row.FavoriteKey))
        {
            _favorites.Add(row.FavoriteKey);
        }

        row.IsFavorite = _favorites.Contains(row.FavoriteKey);
        try
        {
            var settings = SettingsStore.Load();
            settings.Favorites = _favorites.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            SettingsStore.Save(settings);
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("vbFavSaveFailed")}: {ex.Message}");
            Log.Error(ex, "保存变量收藏失败");
        }

        OnPropertyChanged(nameof(CountText));
        if (FavoritesOnly)
        {
            ApplyFilter();
        }
    }

    // ---------- 第 7 步:新增 / 编辑 / 删除(全部二次确认,写后重读验证) ----------

    [RelayCommand]
    private void NewVariable() => EditCore(null);

    [RelayCommand]
    private void EditVariable(EnvVarRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.TypeDisplay is not ("REG_SZ" or "REG_EXPAND_SZ"))
        {
            SetWarning(UiResources.T("vbErrUnsupportedType"));
            return;
        }

        EditCore(row);
    }

    [RelayCommand]
    private void DeleteVariable(EnvVarRow? row)
    {
        if (row is null)
        {
            return;
        }

        var scopeText = UiResources.T(row.IsUser ? "vbUser" : "vbSystem");
        var sections = new List<ConfirmDialog.Section>
        {
            new(UiResources.T("vbLblTarget"), $"{scopeText} · {row.Name} · {row.TypeDisplay}", false),
            new(UiResources.T("vbOldValue"), row.RawValue, true),
            new(UiResources.T("vbNewValue"), $"({UiResources.T("vbDeletedMark")})", true),
        };
        if (string.Equals(row.Name, "Path", StringComparison.OrdinalIgnoreCase))
        {
            sections.Add(new ConfirmDialog.Section("", UiResources.T("vbWarnDeletePath"), false));
        }
        else
        {
            // 7.2-2:被任一侧 Path 以 %NAME% 引用的变量,删除后条目将无法解析
            var referencing = new List<string>();
            try
            {
                var token = "%" + row.Name + "%";
                var sys = _repository.ReadSystemVariables()
                    .FirstOrDefault(v => v.Name.Equals("Path", StringComparison.OrdinalIgnoreCase));
                var usr = _repository.ReadUserVariables(_user.Sid)
                    .FirstOrDefault(v => v.Name.Equals("Path", StringComparison.OrdinalIgnoreCase));
                if (sys?.RawValue.Contains(token, StringComparison.OrdinalIgnoreCase) == true)
                {
                    referencing.Add(UiResources.T("vbSystem"));
                }

                if (usr?.RawValue.Contains(token, StringComparison.OrdinalIgnoreCase) == true)
                {
                    referencing.Add(UiResources.T("vbUser"));
                }
            }
            catch (Exception)
            {
                // 读取失败不阻塞删除流程,仅省略引用警告
            }

            if (referencing.Count > 0)
            {
                sections.Add(new ConfirmDialog.Section("",
                    string.Format(UiResources.T("vbWarnDeleteReferenced"), string.Join(" / ", referencing), row.Name),
                    false));
            }
        }

        if (!ConfirmDialog.Show(null, UiResources.T("vbConfirmDeleteTitle"),
                UiResources.T("vbConfirmDelete"), true, sections.ToArray()))
        {
            return;
        }

        var scope = row.IsUser ? EnvVarScope.User : EnvVarScope.System;
        try
        {
            _runner.Execute(string.Format(UiResources.T("vbTxDelete"), row.Name),
            [
                new EnvChange
                {
                    Scope = scope,
                    Name = row.Name,
                    Old = new EnvVarSnapshot(row.Kind, row.RawValue),
                    New = null,
                },
            ]);
            Log.Information("已删除环境变量:{Scope}/{Name}", scopeText, row.Name);
            Load();
            if (_all.Any(r => r.Name == row.Name && r.IsUser == row.IsUser))
            {
                SetWarning(UiResources.T("vbVerifyFailed"));
            }
        }
        catch (EnvConflictException cf)
        {
            ShowConflict(cf);
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("vbWriteFailed")}: {EnvErrorText.For(ex)}");
            Log.Error(ex, "删除环境变量失败:{Name}", row.Name);
        }
    }

    private void EditCore(EnvVarRow? existing)
    {
        var dlg = new Views.VariableEditDialog(_user, existing)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dlg.ShowDialog() != true || dlg.Result is not { } r)
        {
            return;
        }

        var scopeText = UiResources.T(r.Scope == EnvVarScope.User ? "vbUser" : "vbSystem");
        var current = _all.FirstOrDefault(x => x.IsUser == (r.Scope == EnvVarScope.User)
            && string.Equals(x.Name, r.Name, StringComparison.Ordinal));
        var kindText = r.Kind == EnvVarKind.ExpandString ? "REG_EXPAND_SZ" : "REG_SZ";

        var sections = new List<ConfirmDialog.Section>
        {
            new(UiResources.T("vbLblTarget"), $"{scopeText} · {r.Name} · {kindText}", false),
            new(current is null ? UiResources.T("vbOldValueNew") : UiResources.T("vbOldValue"),
                current?.RawValue ?? "-", true),
            new(UiResources.T("vbNewValue"), r.Value, true),
        };

        if (!ConfirmDialog.Show(dlg, UiResources.T("vbConfirmTitle"),
                UiResources.T("vbConfirmSave"), false, sections.ToArray()))
        {
            return;
        }

        var baseline = existing is null ? null : new EnvVarSnapshot(existing.Kind, existing.RawValue);
        try
        {
            _runner.Execute(string.Format(
                    UiResources.T(baseline is null ? "vbTxCreate" : "vbTxUpdate"), r.Name),
            [
                new EnvChange
                {
                    Scope = r.Scope,
                    Name = r.Name,
                    Old = baseline,
                    New = new EnvVarSnapshot(r.Kind, r.Value),
                },
            ]);
            Log.Information("已写入环境变量:{Scope}/{Name}(类型 {Kind})", scopeText, r.Name, kindText);
            Load();
            var after = _all.FirstOrDefault(x => x.IsUser == (r.Scope == EnvVarScope.User)
                && string.Equals(x.Name, r.Name, StringComparison.Ordinal));
            if (after is null || after.RawValue != r.Value)
            {
                SetWarning(UiResources.T("vbVerifyFailed"));
            }
        }
        catch (EnvConflictException cf)
        {
            ShowConflict(cf);
        }
        catch (Exception ex)
        {
            SetWarning($"{UiResources.T("vbWriteFailed")}: {EnvErrorText.For(ex)}");
            Log.Error(ex, "写入环境变量失败:{Name}", r.Name);
        }
    }

    /// <summary>第 8 步:检测到外部修改时展示“原基线 / 当前值 / 目标值”,停止覆盖。</summary>
    private void ShowConflict(EnvConflictException cf)
    {
        static string Snap(EnvVarSnapshot? s) => s is null ? "-" : $"{s.Kind switch { EnvVarKind.ExpandString => "REG_EXPAND_SZ", _ => "REG_SZ" }}\n{s.Value}";
        Log.Warning("检测到外部修改,已停止覆盖:{Name}", cf.Change.Name);
        ConfirmDialog.Show(null, UiResources.T("vbConflictTitle"), UiResources.T("vbConflictDismiss"), true,
            new ConfirmDialog.Section(UiResources.T("vbBaseline"), Snap(cf.Change.Old), true),
            new ConfirmDialog.Section(UiResources.T("vbLiveValue"), Snap(cf.Live), true),
            new ConfirmDialog.Section(UiResources.T("vbTargetValue"), Snap(cf.Change.New), true));
    }

    private void SetWarning(string message)
    {
        Warning = message;
        OnPropertyChanged(nameof(HasWarning));
    }

    private void Load()
    {
        Warning = null;
        _all = [];
        try
        {
            _favorites = SettingsStore.Load().Favorites
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "读取收藏列表失败,按空处理");
            _favorites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            if (_user.Success && _user.Sid is not null)
            {
                _all.AddRange(_repository.ReadUserVariables(_user.Sid)
                    .Select(e => new EnvVarRow(e, _favorites.Contains($"{(e.Scope == EnvVarScope.User ? "user" : "system")}|{e.Name}"))));
            }
            else
            {
                Warning = UiResources.T("vbWarnNoUser");
            }

            _all.AddRange(_repository.ReadSystemVariables()
                .Select(e => new EnvVarRow(e, _favorites.Contains($"{(e.Scope == EnvVarScope.User ? "user" : "system")}|{e.Name}"))));
        }
        catch (Exception ex)
        {
            Warning = $"{UiResources.T("vbLoadFailed")}: {ex.Message}";
            Log.Error(ex, "读取环境变量注册表失败");
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var term = SearchText.Trim();
        Rows.Clear();
        foreach (var r in _all)
        {
            if (ScopeFilter == "user" && !r.IsUser) continue;
            if (ScopeFilter == "system" && r.IsUser) continue;
            if (FavoritesOnly && !r.IsFavorite) continue;
            if (term.Length > 0
                && !r.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !r.RawValue.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Rows.Add(r);
        }

        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(CountText));
    }
}

/// <summary>表格行:EnvVarEntry 的显示包装,含敏感值掩码与复制。</summary>
public sealed partial class EnvVarRow : ObservableObject
{
    private const string Mask = "●●●●●●●●";

    private readonly EnvVarEntry _entry;

    public EnvVarRow(EnvVarEntry entry, bool isFavorite = false)
    {
        _entry = entry;
        IsSensitive = EnvVarSecurity.IsSensitiveName(entry.Name);
        IsFavorite = isFavorite;
    }

    public string Name => _entry.Name;
    public string RawValue => _entry.RawValue;
    public EnvVarKind Kind => _entry.Kind;
    public string TypeDisplay => _entry.KindDisplayName;
    public bool IsUser => _entry.Scope == EnvVarScope.User;
    public bool IsSensitive { get; }
    public string ScopeDisplay => UiResources.T(_entry.Scope == EnvVarScope.User ? "vbUser" : "vbSystem");

    /// <summary>收藏键:与 AppSettings.Favorites 一致,格式 "user|NAME" / "system|NAME"。</summary>
    public string FavoriteKey => $"{(IsUser ? "user" : "system")}|{Name}";

    [ObservableProperty]
    private bool _isFavorite;

    [ObservableProperty]
    private bool _isRevealed;

    public string DisplayValue => IsSensitive && !IsRevealed ? Mask : _entry.RawValue;

    partial void OnIsRevealedChanged(bool value) => OnPropertyChanged(nameof(DisplayValue));

    [RelayCommand]
    private void ToggleReveal() => IsRevealed = !IsRevealed;

    [RelayCommand]
    private void Copy()
    {
        try
        {
            System.Windows.Clipboard.SetText(_entry.RawValue);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "复制变量值到剪贴板失败:{Name}", Name);
        }
    }
}
