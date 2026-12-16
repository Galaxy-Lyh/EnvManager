using EnvManager.App.ViewModels;
using EnvManager.Core.Environment;

namespace EnvManager.App.Views;

public partial class OverviewView : System.Windows.Controls.UserControl
{
    public OverviewView(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        DataContext = new OverviewViewModel(user, repository, runner);
        InitializeComponent();
    }
}
