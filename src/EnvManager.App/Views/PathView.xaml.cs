using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EnvManager.App.ViewModels;
using EnvManager.Core.Environment;
using EnvManager.Windows;

namespace EnvManager.App.Views;

public partial class PathView : UserControl
{
    private PathRow? _dragRow;

    public PathView(InteractiveUserResult user, EnvTransactionRunner runner)
    {
        DataContext = new PathViewModel(user, new RegistryEnvironmentRepository(), runner);
        InitializeComponent();
    }

    // 行内编辑:Enter 提交,Esc 取消,失焦提交
    private void OnEditKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not PathRow row)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            row.CommitCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            row.CancelEditCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnEditLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: PathRow row })
        {
            row.CommitCommand.Execute(null);
        }
    }

    // 命令优先级:回车即查询
    private void OnCmdKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is PathViewModel vm)
        {
            vm.ResolveCommandCommand.Execute(null);
            e.Handled = true;
        }
    }

    // 拖拽排序:同区块内拖动
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragRow = FindRow(e.OriginalSource as DependencyObject);
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && _dragRow is not null)
        {
            DragDrop.DoDragDrop(this, _dragRow, DragDropEffects.Move);
            _dragRow = null;
        }

        base.OnMouseMove(e);
    }

    protected override void OnDrop(DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.Serializable) is not PathRow dragged)
        {
            return;
        }

        var target = FindRow(e.OriginalSource as DependencyObject);
        if (target is null || target.Scope != dragged.Scope || ReferenceEquals(target, dragged))
        {
            return;
        }

        var vm = (PathViewModel)DataContext;
        var rows = dragged.Scope == EnvVarScope.User ? vm.UserRows : vm.SystemRows;
        var from = rows.IndexOf(dragged);
        if (from < 0)
        {
            return;
        }

        rows.RemoveAt(from);
        rows.Insert(Math.Min(rows.IndexOf(target), rows.Count), dragged);
        vm.ReorderCommand.Execute(dragged.Scope);
    }

    private static PathRow? FindRow(DependencyObject? src)
    {
        while (src is not null)
        {
            if (src is FrameworkElement { DataContext: PathRow row })
            {
                return row;
            }

            src = src is Visual ? VisualTreeHelper.GetParent(src) : null;
        }

        return null;
    }
}
