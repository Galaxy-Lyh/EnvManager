using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvManager.App.Services;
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

    public DownloadsViewModel()
    {
        UiResources.LanguageChanged += RefreshFiles;
        RefreshFiles();
    }

    [RelayCommand]
    private void Refresh() => RefreshFiles();

    /// <summary>扫描设置里的下载目录(+ 默认"下载"目录)与其一级子目录中的安装包。</summary>
    private void RefreshFiles()
    {
        Files.Clear();
        var dirs = new List<string>();

        void AddDir(string? d)
        {
            if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d)
                && !dirs.Any(x => string.Equals(Path.GetFullPath(x), Path.GetFullPath(d),
                    StringComparison.OrdinalIgnoreCase)))
            {
                dirs.Add(d!);
            }
        }

        string? primary = null;
        try
        {
            var s = SettingsStore.Load();
            AddDir(s.DownloadDirectory);
            primary = s.DownloadDirectory;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "读取下载目录失败");
        }

        var commonData = System.Environment.GetFolderPath(
            System.Environment.SpecialFolder.CommonApplicationData);
        AddDir(VersionsViewModel.DefaultDownloadFolder(commonData));
        AddDir(Path.Combine(commonData, "EnvManager", "downloads"));

        foreach (var dir in dirs.ToList())
        {
            AddDir(Path.Combine(dir, "update"));
            AddDir(Path.Combine(dir, "tools"));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir)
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
                Log.Warning(ex, "扫描下载目录失败:{Dir}", dir);
            }
        }

        var ordered = Files.OrderByDescending(f => f.MTime).Take(200).ToList();
        Files.Clear();
        foreach (var f in ordered)
        {
            Files.Add(f);
        }

        DirText = string.Join(" · ", dirs);
        HasDirs = dirs.Count > 0;
        PrimaryDir = primary ?? dirs.FirstOrDefault() ?? "";
    }

    /// <summary>主下载目录(设置值优先),供"打开下载目录"按钮。</summary>
    public string PrimaryDir { get; private set; } = "";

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
