using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using EnvManager.App.Services;
using EnvManager.Core.Environment;

namespace EnvManager.App.Views;

/// <summary>智能清理建议列表(勾选后加入草稿,保存前可放弃)。</summary>
public partial class CleanSuggestDialog : Window
{
    public sealed partial class Row(PathCleanSuggestion suggestion) : ObservableObject
    {
        public PathCleanSuggestion Suggestion { get; } = suggestion;

        [ObservableProperty]
        private bool _isChecked = suggestion.DefaultSelected;

        public string KindText => UiResources.T(Suggestion.Kind switch
        {
            CleanKind.Duplicate => "ptIssueDup",
            CleanKind.Blank => "ptIssueBlank",
            _ => "ptIssueMissing",
        });

        public string ScopeText => UiResources.T(Suggestion.Scope == EnvVarScope.User ? "vbUser" : "vbSystem");

        public string Display => string.IsNullOrWhiteSpace(Suggestion.Raw) ? "∅" : Suggestion.Raw;
    }

    private CleanSuggestDialog(IEnumerable<Row> rows)
    {
        InitializeComponent();
        Items.ItemsSource = rows.ToList();
    }

    /// <summary>返回 null 表示取消;否则为勾选要删除的建议条目。</summary>
    public static List<PathCleanSuggestion>? Show(Window? owner, IReadOnlyList<PathCleanSuggestion> suggestions)
    {
        var rows = suggestions.Select(s => new Row(s)).ToList();
        var dlg = new CleanSuggestDialog(rows)
        {
            Owner = owner ?? System.Windows.Application.Current.MainWindow,
        };
        return dlg.ShowDialog() == true
            ? rows.Where(r => r.IsChecked).Select(r => r.Suggestion).ToList()
            : null;
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
