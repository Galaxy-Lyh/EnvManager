using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using EnvManager.App.Services;

namespace EnvManager.App.Views;

/// <summary>主题化文件夹浏览对话框:跟随应用明暗主题,文字自适应,
/// 替代原生 OpenFolderDialog(其深色模式在 Windows 10 上树视图文字不可读)。</summary>
public partial class FolderBrowserDialog : Window
{
    private const string Dummy = "…";

    public string? SelectedFolder { get; private set; }

    public FolderBrowserDialog(string title, string? initialPath = null)
    {
        InitializeComponent();
        TitleText.Text = title;
        ChooseButton.Content = UiResources.T("fbChoose");
        CancelButton.Content = UiResources.T("vbCancel");
        LoadRoots();
        if (!string.IsNullOrWhiteSpace(initialPath))
        {
            Loaded += (_, _) => ExpandTo(initialPath!);
        }
    }

    private void LoadRoots()
    {
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception)
        {
            return;
        }

        foreach (var d in drives)
        {
            try
            {
                if (!d.IsReady)
                {
                    continue;
                }
            }
            catch (Exception)
            {
                continue;
            }

            var root = d.Name.TrimEnd('\\');
            var label = root + "\\";
            string? vol = null;
            try { vol = d.VolumeLabel; } catch (Exception) { }
            if (!string.IsNullOrEmpty(vol))
            {
                label = $"{vol} ({label})";
            }

            Tree.Items.Add(MakeNode(root, label));
        }
    }

    private TreeViewItem MakeNode(string path, string label)
    {
        var item = new TreeViewItem { Header = label, Tag = path };
        item.Items.Add(new TreeViewItem { Header = Dummy });
        item.Expanded += OnExpanded;
        return item;
    }

    private void OnExpanded(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not TreeViewItem item)
        {
            return;
        }

        // 仅当还挂着占位子节点时才真正枚举
        if (item.Items.Count != 1 || (item.Items[0] as TreeViewItem)?.Header as string != Dummy)
        {
            return;
        }

        item.Items.Clear();
        var path = (string)item.Tag;
        foreach (var dir in EnumSubDirs(path))
        {
            var name = Path.GetFileName(dir);
            if (string.IsNullOrEmpty(name))
            {
                name = dir;
            }

            item.Items.Add(MakeNode(dir, name));
        }
    }

    private static IEnumerable<string> EnumSubDirs(string root)
    {
        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(root);
        }
        catch (Exception)
        {
            return [];
        }

        return dirs.Where(Visible).OrderBy(d => d, StringComparer.OrdinalIgnoreCase);

        static bool Visible(string dir)
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith("$", StringComparison.Ordinal)
                || name.StartsWith(".", StringComparison.Ordinal))
            {
                return false;
            }

            try
            {
                var attr = File.GetAttributes(dir);
                return (attr & (FileAttributes.Hidden | FileAttributes.System)) == 0;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }

    /// <summary>逐级展开并选中 initialPath;路径不存在时停在最深存在的祖先。</summary>
    private void ExpandTo(string initialPath)
    {
        try
        {
            var full = Path.GetFullPath(initialPath).TrimEnd('\\');
            if (!Directory.Exists(full))
            {
                return;
            }

            TreeViewItem? current = null;
            foreach (var seg in full.Split('\\'))
            {
                if (current is null)
                {
                    current = Tree.Items.OfType<TreeViewItem>().FirstOrDefault(i =>
                        string.Equals((string)i.Tag, seg, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    current.IsExpanded = true;
                    // IsExpanded 触发同步的 Expanded 事件,子节点此刻已填充
                    current = current.Items.OfType<TreeViewItem>().FirstOrDefault(i =>
                        string.Equals((string)i.Tag,
                            Path.Combine((string)current!.Tag, seg), StringComparison.OrdinalIgnoreCase));
                }

                if (current is null)
                {
                    return;
                }
            }

            if (current is not null)
            {
                current.IsSelected = true;
                current.BringIntoView();
            }
        }
        catch (Exception)
        {
            // 定位失败不影响对话框使用
        }
    }

    private void OnSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        var path = (e.NewValue as TreeViewItem)?.Tag as string;
        PathText.Text = path ?? "";
        ChooseButton.IsEnabled = path is not null;
    }

    private void OnChoose(object sender, RoutedEventArgs e)
    {
        SelectedFolder = (Tree.SelectedItem as TreeViewItem)?.Tag as string;
        if (SelectedFolder is not null)
        {
            DialogResult = true;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
