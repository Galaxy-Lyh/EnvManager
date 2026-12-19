using System.Windows.Controls;
using EnvManager.App.ViewModels;

namespace EnvManager.App.Views;

public partial class RepairToolsView : UserControl
{
    public RepairToolsView()
    {
        DataContext = new RepairToolsViewModel();
        InitializeComponent();
    }
}
