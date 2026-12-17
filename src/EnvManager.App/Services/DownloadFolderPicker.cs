using System;
using System.IO;
using EnvManager.App.ViewModels;
using EnvManager.Core.Settings;
using Serilog;

namespace EnvManager.App.Services;

/// <summary>安装包保存目录:首次下载弹一次选择框并持久化到设置,之后所有下载直接复用,不再询问。</summary>
public static class DownloadFolderPicker
{
    /// <summary>返回 null 表示用户取消(仅首次会弹框)。</summary>
    public static string? PickOnce()
    {
        var settings = SettingsStore.Load();
        if (!string.IsNullOrWhiteSpace(settings.DownloadDirectory)
            && Directory.Exists(settings.DownloadDirectory))
        {
            return settings.DownloadDirectory;
        }

        try
        {
            var commonData = System.Environment.GetFolderPath(
                System.Environment.SpecialFolder.CommonApplicationData);
            var dlg = new Views.FolderBrowserDialog(
                UiResources.T("vrSaveDirTitle"),
                VersionsViewModel.DefaultDownloadFolder(commonData))
            {
                Owner = System.Windows.Application.Current.MainWindow,
            };
            if (dlg.ShowDialog() != true || dlg.SelectedFolder is null)
            {
                return null;
            }

            settings.DownloadDirectory = dlg.SelectedFolder;
            SettingsStore.Save(settings);
            Log.Information("下载保存目录已选定并记住:{Dir}", dlg.SelectedFolder);
            return dlg.SelectedFolder;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "选择保存目录失败");
            return null;
        }
    }
}
