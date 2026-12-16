using System.Windows.Controls;
using EnvManager.App.ViewModels;
using EnvManager.Core.Environment;

namespace EnvManager.App.Views;

public partial class VersionsView : UserControl
{
    public VersionsView(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        DataContext = new VersionsViewModel(user, repository, runner);
        InitializeComponent();
    }
}
