using System.Windows;
using System.Windows.Input;

namespace EnvManager.App.Views;

/// <summary>单行文本输入对话框。</summary>
public partial class InputDialog : Window
{
    public InputDialog(string title, string prompt, string okText, string initial)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        PromptText.Text = prompt;
        OkButton.Content = okText;
        InputBox.Text = initial;
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    public string Value => InputBox.Text;

    /// <summary>返回 null 表示取消。</summary>
    public static string? Show(Window? owner, string title, string prompt, string okText, string initial = "")
    {
        var dlg = new InputDialog(title, prompt, okText, initial)
        {
            Owner = owner ?? Application.Current.MainWindow,
        };
        return dlg.ShowDialog() == true ? dlg.Value : null;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            DialogResult = true;
        }
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
