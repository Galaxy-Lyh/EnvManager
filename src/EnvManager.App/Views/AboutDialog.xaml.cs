using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;
using EnvManager.App.Services;
using Serilog;

namespace EnvManager.App.Views;

/// <summary>左下角 ⓘ 弹出的关于窗口:作者与 GitHub 仓库信息,链接可直接点击打开浏览器。</summary>
public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();
        var ver = typeof(App).Assembly.GetName().Version?.ToString(3);
        Title = UiResources.T("abTitle");
        TitleText.Text = UiResources.T("appName");
        VersionText.Text = $"V{ver} · {UiResources.T("abIntro")}";
        NickLabel.Text = UiResources.T("abNick");
        RepoLabel.Text = UiResources.T("abRepo");
        HomeLabel.Text = UiResources.T("abAuthorHome");
        IssuesLabel.Text = UiResources.T("abIssues");
        EmailLabel.Text = UiResources.T("abEmail");
        QqLabel.Text = UiResources.T("abQQ");
        LicenseLabel.Text = UiResources.T("abLicense");
    }

    private void OnNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开链接失败:{Url}", e.Uri.AbsoluteUri);
        }

        e.Handled = true;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
