using EnvManager.App.ViewModels;

namespace EnvManager.App.Views;

/// <summary>下载页:全局下载任务 + 下载目录安装包文件。</summary>
public partial class DownloadsView : System.Windows.Controls.UserControl
{
    public DownloadsView()
    {
        DataContext = new DownloadsViewModel();
        InitializeComponent();
    }
}
