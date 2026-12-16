using System.Windows.Controls;
using EnvManager.App.ViewModels;

namespace EnvManager.App.Views;

public partial class RuntimeView : UserControl
{
    public RuntimeView()
    {
        DataContext = new RuntimeViewModel();
        InitializeComponent();
    }
}
