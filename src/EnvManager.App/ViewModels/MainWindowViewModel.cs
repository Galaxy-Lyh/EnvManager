using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.App.Views;
using EnvManager.Core.Environment;
using EnvManager.Core.Settings;
using EnvManager.Core.Update;
using EnvManager.Windows;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>主窗口外壳:导航切换页面,主题/语言切换并持久化。</summary>
public partial class MainWindowViewModel : ObservableObject
{
    private readonly List<NavItem> _items = [];

    public ObservableCollection<NavEntry> NavEntries { get; } = [];

    [ObservableProperty]
    private NavItem? _selectedItem;

    [ObservableProperty]
    private object? _currentPage;

    [ObservableProperty]
    private string _currentTitle = "";

    /// <summary>语言按钮文本:中文界面显示 EN,英文界面显示 中。</summary>
    public string LanguageLabel => UiResources.T("langLabel");

    /// <summary>窗口标题:仅软件名,随语言切换。</summary>
    public string WindowTitle => UiResources.T("appName");

    /// <summary>侧栏品牌名旁的版本号(随程序集版本自动更新)。</summary>
    public string AppVersionText => $"V{typeof(App).Assembly.GetName().Version?.ToString(3)}";

    /// <summary>主题按钮字形:深色显示太阳,浅色显示月亮,跟随系统显示设备图标。</summary>
    public string ThemeGlyph => UiResources.Theme == "system"
        ? char.ConvertFromUtf32(0xE770)
        : UiResources.EffectiveTheme == "light"
            ? char.ConvertFromUtf32(0xE708)
            : char.ConvertFromUtf32(0xE706);

    public MainWindowViewModel()
    {
        InteractiveUser = App.InteractiveUser;
        if (!InteractiveUser.Success)
        {
            Log.Warning("交互用户识别失败:{Error};用户作用域写入将被禁止", InteractiveUser.Error);
        }

        var sid = InteractiveUser.Success ? InteractiveUser.Sid : null;
        _repo = new RegistryEnvironmentRepository();
        var writer = new RegistryEnvironmentWriter();
        var commonData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData);
        var profile = ProfilePathResolver.Resolve(sid);
        var userSnapDir = profile is not null
            ? System.IO.Path.Combine(profile, @"AppData\Roaming\EnvManager\snapshots\user")
            : System.IO.Path.Combine(commonData, "EnvManager", "snapshots", $"user-{sid ?? "unknown"}");
        _userSnapDir = userSnapDir;
        Runner = new EnvTransactionRunner(
            _repo, writer,
            new FileSnapshotStore(userSnapDir, System.IO.Path.Combine(commonData, "EnvManager", "snapshots", "system")),
            sid);

        UiResources.LanguageChanged += RebuildNav;
        DownloadHub.ActiveChanged += UpdateDownloadsBadge;
        RebuildNav();
        SelectedItem = _items[0];
    }

    /// <summary>侧栏「下载」右侧角标:进行中任务数(①②…⑩+),0 时隐藏。</summary>
    private void UpdateDownloadsBadge()
    {
        var n = 0;
        foreach (var t in DownloadHub.Tasks)
        {
            if (t.IsLive)
            {
                n++;
            }
        }

        var item = _items.Find(i => i.Key == "downloads");
        if (item is not null)
        {
            item.Badge = n switch
            {
                0 => "",
                <= 10 => ((char)(0x2460 + n - 1)).ToString(),
                _ => "⑩+",
            };
        }
    }

    /// <summary>第 4 步识别出的交互用户,后续用户作用域读写以此为准。</summary>
    public InteractiveUserResult InteractiveUser { get; }

    /// <summary>跨页跳转(如检测页"下载安装"→版本页)。</summary>
    public void NavigateToKey(string key)
    {
        var item = _items.Find(i => i.Key == key);
        if (item is not null)
        {
            SelectedItem = item;
        }
    }

    /// <summary>第 9 步:写入事务执行器(写入+快照+撤销),各页面共享。</summary>
    public EnvTransactionRunner Runner { get; }

    private readonly RegistryEnvironmentRepository _repo;
    private readonly string _userSnapDir;

    public string UserDisplayName => InteractiveUser.Success
        ? InteractiveUser.UserName ?? "?"
        : UiResources.T("userUnknown");

    public string UserInitial => string.IsNullOrEmpty(UserDisplayName)
        ? "?"
        : UserDisplayName[..1].ToUpperInvariant();

    public string UserBadge => InteractiveUser.Success && !InteractiveUser.IsSameAsProcessUser
        ? UiResources.T("crossAccount")
        : UiResources.T("admin");

    [RelayCommand]
    private void ShowSessionInfo()
    {
        var dlg = new AboutDialog
        {
            Owner = System.Windows.Application.Current?.MainWindow,
        };
        dlg.ShowDialog();
    }

    private static string Glyph(int codePoint) => char.ConvertFromUtf32(codePoint);

    /// <summary>按当前语言资源重建导航列表(标题本地化)。</summary>
    private void RebuildNav()
    {
        var selectedKey = SelectedItem?.Key;
        _items.Clear();
        _items.AddRange(
        [
            new NavItem { Key = "overview", Title = UiResources.T("navOverview"), Glyph = Glyph(0xE8A9), CreatePage = () => new OverviewView(InteractiveUser, _repo, Runner) },
            new NavItem { Key = "detect", Title = UiResources.T("navDetect"), Glyph = Glyph(0xE721), CreatePage = () => new DetectView(InteractiveUser, _repo, Runner) },
            new NavItem { Key = "path", Title = UiResources.T("navPath"), Glyph = Glyph(0xE71B), CreatePage = () => new PathView(InteractiveUser, Runner) },
            new NavItem { Key = "versions", Title = UiResources.T("navVersions"), Glyph = Glyph(0xE8F1), CreatePage = () => new VersionsView(InteractiveUser, _repo, Runner) },
            new NavItem { Key = "runtime", Title = UiResources.T("navRuntime"), Glyph = Glyph(0xE8D2), CreatePage = () => new RuntimeView() },
            new NavItem { Key = "repair", Title = UiResources.T("navRepair"), Glyph = Glyph(0xE7FC), CreatePage = () => new RepairToolsView() },
            new NavItem { Key = "downloads", Title = UiResources.T("navDownloads"), Glyph = Glyph(0xE896), CreatePage = () => new DownloadsView() },
            new NavItem { Key = "variables", Title = UiResources.T("navVariables"), Glyph = Glyph(0xE8EC), CreatePage = () => new VariablesView(InteractiveUser, Runner) },
            new NavItem { Key = "history", Title = UiResources.T("navHistory"), Glyph = Glyph(0xE823), CreatePage = () => new HistoryView(Runner, _userSnapDir) },
            new NavItem { Key = "settings", Title = UiResources.T("navSettings"), Glyph = Glyph(0xE713), CreatePage = () => new SettingsView(InteractiveUser, _repo, Runner) },
        ]);

        NavEntries.Clear();
        NavEntries.Add(new NavHeader { Title = UiResources.T("grpWorkspace") });
        foreach (var item in _items.FindAll(i => i.Key is not ("history" or "settings")))
        {
            NavEntries.Add(item);
        }

        NavEntries.Add(new NavHeader { Title = UiResources.T("grpSystem") });
        foreach (var item in _items.FindAll(i => i.Key is "history" or "settings"))
        {
            NavEntries.Add(item);
        }

        var restored = _items.Find(i => i.Key == selectedKey) ?? SelectedItem;
        if (restored is not null)
        {
            SelectedItem = restored;
            CurrentTitle = restored.Title;
        }

        OnPropertyChanged(nameof(LanguageLabel));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(ThemeGlyph));
        OnPropertyChanged(nameof(UserDisplayName));
        OnPropertyChanged(nameof(UserInitial));
        OnPropertyChanged(nameof(UserBadge));
        UpdateDownloadsBadge();
    }

    partial void OnSelectedItemChanged(NavItem? value)
    {
        if (value is null)
        {
            return;
        }

        CurrentPage = value.CreatePage();
        CurrentTitle = value.Title;
    }

    // ---------- 第 20 步:Ctrl+K 全局跳到变量搜索 ----------

    private bool _focusSearchPending;

    /// <summary>已在变量页时,请求直接聚焦搜索框。</summary>
    public event EventHandler? SearchFocusRequested;

    /// <summary>概览页快捷入口:按导航键切换页面。</summary>
    public void SelectNav(string key)
    {
        var item = _items.Find(i => i.Key == key);
        if (item is not null)
        {
            SelectedItem = item;
        }
    }

    [RelayCommand]
    private void GoToSearch() => GoToVariablesSearch();

    public void GoToVariablesSearch()    {
        var item = _items.Find(i => i.Key == "variables");
        if (item is null)
        {
            return;
        }

        if (SelectedItem == item)
        {
            SearchFocusRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        _focusSearchPending = true;
        SelectedItem = item;
    }

    /// <summary>变量页加载时消费一次“待聚焦搜索”请求。</summary>
    public bool ConsumeFocusSearchPending()
    {
        if (!_focusSearchPending)
        {
            return false;
        }

        _focusSearchPending = false;
        return true;
    }

    [RelayCommand]
    private void ToggleLanguage()
    {
        var settings = SettingsStore.Load();
        settings.Language = UiResources.Language == "zh" ? "en" : "zh";
        SettingsStore.Save(settings);
        UiResources.Apply(settings.Theme, settings.Language);
    }

    /// <summary>第 22 步:启动静默检查更新(开关打开则每次启动都查,失败静默记录不弹窗)。</summary>
    public void TryStartupUpdateCheck()
    {
        var settings = SettingsStore.Load();
        if (!settings.CheckUpdateOnStart || string.IsNullOrWhiteSpace(settings.UpdateRepo))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("EnvManager/update");
                var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
                var res = await new UpdateService(http)
                    .CheckAsync(settings.UpdateRepo!, settings.UpdateChannel, version, default);
                settings.LastUpdateCheckAt = DateTimeOffset.Now;
                SettingsStore.Save(settings);
                if (res.IsNewer && res.Latest is not null)
                {
                    Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        if (MessageBox.Show(
                                $"发现新版本 {res.Latest!.Version}(当前 {version})。\n是否前往设置页下载更新?",
                                UiResources.T("stUpdateTitle"), MessageBoxButton.YesNo,
                                MessageBoxImage.Information) == MessageBoxResult.Yes)
                        {
                            SelectNav("settings");
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                Log.Information(ex, "启动检查更新失败(静默,不影响主功能)");
            }
        });
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        var settings = SettingsStore.Load();
        settings.Theme = UiResources.Theme switch
        {
            "dark" => "light",
            "light" => "system",
            _ => "dark",
        };
        SettingsStore.Save(settings);
        UiResources.Apply(settings.Theme, settings.Language);
    }
}
