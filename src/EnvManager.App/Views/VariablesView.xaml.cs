using System;
using EnvManager.App.ViewModels;
using EnvManager.Core.Environment;
using EnvManager.Windows;

namespace EnvManager.App.Views;

public partial class VariablesView : System.Windows.Controls.UserControl
{
    private MainWindowViewModel? _shell;

    public VariablesView(InteractiveUserResult user, EnvTransactionRunner runner)
    {
        DataContext = new VariablesViewModel(
            user, new RegistryEnvironmentRepository(), runner);
        InitializeComponent();
        Loaded += OnLoadedFocus;
        Unloaded += (_, _) =>
        {
            if (_shell is not null)
            {
                _shell.SearchFocusRequested -= OnShellFocusRequested;
                _shell = null;
            }
        };
    }

    private void OnLoadedFocus(object sender, System.Windows.RoutedEventArgs e)
    {
        if (System.Windows.Application.Current.MainWindow?.DataContext is not MainWindowViewModel shell)
        {
            return;
        }

        _shell = shell;
        shell.SearchFocusRequested -= OnShellFocusRequested;
        shell.SearchFocusRequested += OnShellFocusRequested;
        if (shell.ConsumeFocusSearchPending())
        {
            FocusSearch();
        }
    }

    private void OnShellFocusRequested(object? sender, EventArgs e) => Dispatcher.BeginInvoke(FocusSearch);

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }
}
