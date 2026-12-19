using System.Windows;
using EnvManager.App.Services;
using EnvManager.App.ViewModels;

namespace EnvManager.App;

/// <summary>应用主窗口:外壳与导航。</summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var vm = new MainWindowViewModel();
        DataContext = vm;
        // 标题=本地化名称+版本号;语言切换时同步刷新(绑定在 BAML 层不可靠,直接赋值)
        Title = vm.WindowTitle;
        UiResources.LanguageChanged += () => Dispatcher.BeginInvoke(() => Title = vm.WindowTitle);
        // 渲染后做一次静默更新检查(开关打开即每次启动都查,失败不打扰)
        ContentRendered += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.TryStartupUpdateCheck();
            }
        };
    }

    /// <summary>第 20 步:Ctrl+K 跳转到变量页并聚焦搜索框。</summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.K
            && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0
            && DataContext is MainWindowViewModel vm)
        {
            vm.GoToVariablesSearch();
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }
}
