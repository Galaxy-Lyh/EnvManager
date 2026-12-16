using System.Windows;
using System.Windows.Controls;
using EnvManager.App.Services;
using EnvManager.App.ViewModels;
using EnvManager.Core.Environment;

namespace EnvManager.App.Views;

/// <summary>新增/编辑普通环境变量(REG_SZ / REG_EXPAND_SZ)的对话框。</summary>
public partial class VariableEditDialog : Window
{
    public sealed record Output(string Name, EnvVarKind Kind, EnvVarScope Scope, string Value);

    public Output? Result { get; private set; }

    private readonly bool _isNew;

    public VariableEditDialog(InteractiveUserResult user, EnvVarRow? existing)
    {
        _isNew = existing is null;
        InitializeComponent();

        var userAvailable = user.Success && user.Sid is not null;
        if (!userAvailable)
        {
            ((ComboBoxItem)ScopeBox.Items[0]).IsEnabled = false;
        }

        if (existing is null)
        {
            ScopeBox.SelectedIndex = userAvailable ? 0 : 1;
            KindBox.SelectedIndex = 0;
            NameBox.Focus();
        }
        else
        {
            NameBox.Text = existing.Name;
            NameBox.IsEnabled = false;
            ValueBox.Text = existing.RawValue;
            ScopeBox.SelectedIndex = existing.IsUser ? 0 : 1;
            ScopeBox.IsEnabled = false;
            KindBox.SelectedIndex = existing.TypeDisplay == "REG_EXPAND_SZ" ? 1 : 0;
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var nameErr = EnvVarValidation.CheckName(name);
        if (nameErr != NameError.None)
        {
            ShowError(UiResources.T(nameErr switch
            {
                NameError.Empty => "vbErrEmptyName",
                NameError.TooLong => "vbErrNameTooLong",
                _ => "vbErrNameChar",
            }));
            return;
        }

        var value = ValueBox.Text;
        if (EnvVarValidation.IsValueInvalid(value))
        {
            ShowError(UiResources.T("vbErrNameChar"));
            return;
        }

        Result = new Output(
            name,
            KindBox.SelectedIndex == 1 ? EnvVarKind.ExpandString : EnvVarKind.String,
            ScopeBox.SelectedIndex == 0 ? EnvVarScope.User : EnvVarScope.System,
            value);
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
