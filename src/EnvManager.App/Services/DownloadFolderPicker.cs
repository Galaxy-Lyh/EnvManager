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

        var commonData = System.Environment.GetFolderPath(
            System.Environment.SpecialFolder.CommonApplicationData);
        try
        {
            var folder = ShellFolderPicker.Pick(
                UiResources.T("vrSaveDirTitle"),
                VersionsViewModel.DefaultDownloadFolder(commonData));
            if (folder is null)
            {
                return null;
            }

            settings.DownloadDirectory = folder;
            SettingsStore.Save(settings);
            Log.Information("下载保存目录已选定并记住:{Dir}", folder);
            return folder;
        }
        catch (Exception ex)
        {
            // 弹框本身故障时回退默认目录,不让下载莫名变成"取消下载"
            Log.Warning(ex, "选择保存目录失败,回退默认目录");
            var fallback = VersionsViewModel.DefaultDownloadFolder(commonData);
            try
            {
                Directory.CreateDirectory(fallback);
            }
            catch (Exception)
            {
                return null;
            }

            return fallback;
        }
    }
}
