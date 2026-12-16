using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using EnvManager.App.Services;
using EnvManager.Core.Environment;

namespace EnvManager.App.Views;

/// <summary>导出配置:勾选要导出的变量(敏感变量默认不勾选)。</summary>
public partial class ExportDialog : System.Windows.Window
{
    private readonly List<ExportRow> _rows;

    public ExportDialog(IReadOnlyList<ExportRow> rows)
    {
        _rows = rows.ToList();
        InitializeComponent();
        Items.ItemsSource = _rows;
        UpdateCount();
    }

    /// <summary>用户勾选的变量(仅 Export 后有效)。</summary>
    public List<EnvVarEntry> SelectedEntries { get; } = [];

    private void OnSelectAll(object sender, System.Windows.RoutedEventArgs e)
    {
        foreach (var r in _rows) r.IsChecked = true;
        UpdateCount();
    }

    private void OnInvert(object sender, System.Windows.RoutedEventArgs e)
    {
        foreach (var r in _rows) r.IsChecked = !r.IsChecked;
        UpdateCount();
    }

    private void OnClear(object sender, System.Windows.RoutedEventArgs e)
    {
        foreach (var r in _rows) r.IsChecked = false;
        UpdateCount();
    }

    private void OnRowChecked(object sender, System.Windows.RoutedEventArgs e) => UpdateCount();

    private void UpdateCount() =>
        CountText.Text = string.Format(UiResources.T("expCount"), _rows.Count(r => r.IsChecked));

    private void OnExport(object sender, System.Windows.RoutedEventArgs e)
    {
        SelectedEntries.AddRange(_rows.Where(r => r.IsChecked).Select(r => r.Entry));
        if (SelectedEntries.Count == 0)
        {
            return;
        }

        DialogResult = true;
    }

    private void OnCancel(object sender, System.Windows.RoutedEventArgs e) => DialogResult = false;

    /// <summary>导出列表行。</summary>
    public sealed partial class ExportRow : ObservableObject
    {
        public ExportRow(EnvVarEntry entry)
        {
            Entry = entry;
            IsSensitive = EnvVarSecurity.IsSensitiveName(entry.Name);
        }

        public EnvVarEntry Entry { get; }
        public string Name => Entry.Name;
        public string TypeDisplay => Entry.KindDisplayName;
        public string ScopeDisplay => UiResources.T(Entry.Scope == EnvVarScope.User ? "vbUser" : "vbSystem");
        public bool IsSensitive { get; }

        [ObservableProperty]
        private bool _isChecked;
    }
}
