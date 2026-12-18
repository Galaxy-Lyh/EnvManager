using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace EnvManager.App.Views;

/// <summary>写入前的差异确认对话框(旧值/新值)。</summary>
public partial class ConfirmDialog : Window
{
    public sealed class Section(string label, string value, bool mono)
    {
        public string Label { get; } = label;
        public string Value { get; } = value;
        public FontFamily MonoFont { get; } = mono ? new FontFamily("Consolas") : new FontFamily("Segoe UI");
        /// <summary>渲染为复选框(Value 作为勾选文案);确认后调用方读取 Checked。</summary>
        public bool IsCheck { get; init; }
        public bool Checked { get; set; }
    }

    public ConfirmDialog(string title, string okText, bool danger, IEnumerable<Section> sections)
    {
        InitializeComponent();
        TitleText.Text = title;
        OkButton.Content = okText;
        Items.ItemsSource = sections.ToList();
        if (danger)
        {
            OkButton.Background = (Brush)FindResource("DangerBrush");
        }
    }

    public static bool Show(Window? owner, string title, string okText, bool danger, params Section[] sections)
    {
        var dlg = new ConfirmDialog(title, okText, danger, sections)
        {
            Owner = owner ?? System.Windows.Application.Current.MainWindow,
        };
        return dlg.ShowDialog() == true;
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
