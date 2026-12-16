using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using EnvManager.App.Services;
using EnvManager.App.ViewModels;
using EnvManager.Core.Environment;

namespace EnvManager.App.Views;

public partial class DetectView : UserControl
{
    public DetectView(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        DataContext = new DetectViewModel(user, repository, runner);
        InitializeComponent();
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ToolCard { Info.CommandPath: not null } card })
        {
            try
            {
                Process.Start("explorer.exe", $"/select,\"{card.Info.CommandPath}\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, UiResources.T("dtOpenFailed"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ToolCard { Info.CommandPath: not null } card })
        {
            try
            {
                Clipboard.SetText(card.Info.CommandPath!);
            }
            catch (Exception)
            {
                // 剪贴板偶发占用,忽略
            }
        }
    }
}
