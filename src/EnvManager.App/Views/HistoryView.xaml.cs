using EnvManager.App.ViewModels;
using EnvManager.Core.Environment;

namespace EnvManager.App.Views;

public partial class HistoryView : System.Windows.Controls.UserControl
{
    public HistoryView(EnvTransactionRunner runner, string? snapshotDir = null)
    {
        DataContext = new HistoryViewModel(runner, snapshotDir);
        InitializeComponent();
    }
}
