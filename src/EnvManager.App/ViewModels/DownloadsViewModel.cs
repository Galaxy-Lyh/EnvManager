using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
using EnvManager.App.Views;
using EnvManager.Core.Settings;
using Serilog;

namespace EnvManager.App.ViewModels;

/// <summary>下载页:汇总本次运行所有模块的下载/安装任务(DownloadHub),
/// 并扫描下载目录列出已保存的安装包,支持打开对应目录。</summary>
public partial class DownloadsViewModel : ObservableObject
{
    private static readonly string[] PackageExt = [".zip", ".exe", ".msi"];

    public ObservableCollection<DownloadTask> Tasks => DownloadHub.Tasks;
    public ObservableCollection<FileRow> Files { get; } = [];

    [ObservableProperty]
    private string _dirText = "";

    [ObservableProperty]
    private bool _hasDirs;

    [ObservableProperty]
    private string? _statusNote;

    public DownloadsViewModel()
    {
        UiResources.LanguageChanged += RefreshFiles;
        RefreshFiles();
    }

    [RelayCommand]
    private void Refresh() => RefreshFiles();

    /// <summary>扫描当前下载目录(设置值,未设置则默认"下载"目录)及其 update/tools 子目录中的安装包。</summary>
    private void RefreshFiles()
    {
        Files.Clear();
        StatusNote = null;

        string? dir = null;
        try
        {
            var s = SettingsStore.Load();
            dir = s.DownloadDirectory;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "读取下载目录失败");
        }

        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            var commonData = System.Environment.GetFolderPath(
                System.Environment.SpecialFolder.CommonApplicationData);
            dir = VersionsViewModel.DefaultDownloadFolder(commonData);
        }

        var dirs = new List<string>();

        void AddDir(string d)
        {
            if (Directory.Exists(d)
                && !dirs.Any(x => string.Equals(Path.GetFullPath(x), Path.GetFullPath(d),
                    StringComparison.OrdinalIgnoreCase)))
            {
                dirs.Add(d);
            }
        }

        AddDir(dir!);
        AddDir(Path.Combine(dir!, "update"));
        AddDir(Path.Combine(dir!, "tools"));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dirs)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(d)
                             .Where(f => PackageExt.Contains(Path.GetExtension(f))))
                {
                    if (!seen.Add(f))
                    {
                        continue;
                    }

                    Files.Add(new FileRow(f));
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "扫描下载目录失败:{Dir}", d);
            }
        }

        var ordered = Files.OrderByDescending(f => f.MTime).Take(200).ToList();
        Files.Clear();
        foreach (var f in ordered)
        {
            Files.Add(f);
        }

        DirText = dirs.FirstOrDefault() ?? "";
        HasDirs = dirs.Count > 0;
        PrimaryDir = dirs.FirstOrDefault() ?? "";
    }

    /// <summary>主下载目录(设置值优先),供"打开下载目录"按钮。</summary>
    public string PrimaryDir { get; private set; } = "";

    [RelayCommand]
    private void ClearHistory() => DownloadHub.ClearFinished();

    /// <summary>修改安装包下载保存目录(设置页只展示,统一在这里改)。</summary>
    [RelayCommand]
    private void ChangeDownloadDir()
    {
        string? folder;
        try
        {
            folder = ShellFolderPicker.Pick(UiResources.T("vrSaveDirTitle"),
                string.IsNullOrWhiteSpace(PrimaryDir) ? null : PrimaryDir);
        }
        catch (Exception ex)
        {
            StatusNote = $"{UiResources.T("dlPickDirFailed")}: {ex.Message}";
            Log.Error(ex, "打开文件夹选择框失败");
            return;
        }

        if (folder is null)
        {
            return;
        }

        try
        {
            var s = SettingsStore.Load();
            s.DownloadDirectory = folder;
            SettingsStore.Save(s);
            Log.Information("下载目录已修改:{Dir}", folder);
        }
        catch (Exception ex)
        {
            StatusNote = $"{UiResources.T("stMirrorSaveFailed")}: {ex.Message}";
            Log.Error(ex, "保存下载目录失败");
            return;
        }

        RefreshFiles();
        StatusNote = string.Format(UiResources.T("dlDirChanged"), folder);
    }

    [RelayCommand]
    private void ClearPackages()
    {
        var n = Files.Count;
        if (n == 0)
        {
            return;
        }

        if (!ConfirmDialog.Show(null, UiResources.T("dlClearPackagesTitle"),
                UiResources.T("dlClearPackagesOk"), true,
                [new ConfirmDialog.Section("", string.Format(UiResources.T("dlClearPackagesPrompt"), n), false)]))
        {
            return;
        }

        var deleted = 0;
        foreach (var f in Files.ToList())
        {
            try
            {
                File.Delete(f.Path);
                deleted++;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "删除安装包失败:{File}", f.Path);
            }
        }

        RefreshFiles();
        StatusNote = string.Format(UiResources.T("dlClearedPackages"), deleted);
    }

    [RelayCommand]
    private void OpenFolderOfTask(DownloadTask? task)
    {
        if (task is null)
        {
            return;
        }

        OpenInExplorer(task.SaveDir, task.FileName);
    }

    [RelayCommand]
    private void OpenFolderOfFile(FileRow? row)
    {
        if (row is not null)
        {
            OpenInExplorer(Path.GetDirectoryName(row.Path) ?? "", Path.GetFileName(row.Path));
        }
    }

    [RelayCommand]
    private void OpenPrimaryDir()
    {
        if (!string.IsNullOrEmpty(PrimaryDir) && Directory.Exists(PrimaryDir))
        {
            OpenInExplorer(PrimaryDir, null);
        }
    }

    [RelayCommand]
    private void CancelTask(DownloadTask? task) => task?.CancelAction?.Invoke();

    /// <summary>资源管理器打开目录并选中文件;路径不存在时静默忽略。</summary>
    private static void OpenInExplorer(string dir, string? file)
    {
        try
        {
            var full = !string.IsNullOrEmpty(file) && !string.IsNullOrEmpty(dir)
                ? Path.Combine(dir, file!)
                : null;
            if (full is not null && File.Exists(full))
            {
                Process.Start("explorer.exe", $"/select,\"{full}\"");
                return;
            }

            if (Directory.Exists(dir))
            {
                Process.Start("explorer.exe", $"\"{dir}\"");
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "打开目录失败:{Dir}", dir);
        }
    }
}

/// <summary>下载目录里的一个安装包文件行。</summary>
public sealed class FileRow
{
    public FileRow(string path)
    {
        Path = path;
        var fi = new FileInfo(path);
        Name = fi.Name;
        SizeBytes = fi.Length;
        MTime = fi.LastWriteTime;
    }

    public string Path { get; }
    public string Name { get; }
    public long SizeBytes { get; }
    public DateTime MTime { get; }
    public string SizeText => VersionsViewModel.FormatBytes(SizeBytes);
    public string TimeText => MTime.ToString("MM-dd HH:mm");
    public string Glyph => Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "\uE8B7" : "\uE7FC";
    public string DirText => System.IO.Path.GetDirectoryName(Path) ?? "";
}
