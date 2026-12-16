using EnvManager.App.ViewModels;
using EnvManager.Core.Environment;

namespace EnvManager.App.Views;

public partial class SettingsView : System.Windows.Controls.UserControl
{
    public SettingsView(InteractiveUserResult user, IEnvironmentRepository repository, EnvTransactionRunner runner)
    {
        DataContext = new SettingsViewModel(user, repository, runner);
        InitializeComponent();
    }
}
