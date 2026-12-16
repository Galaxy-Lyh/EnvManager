using System;
using System.Collections.Generic;
using System.Linq;
using EnvManager.App.Services;
using EnvManager.Core.Config;
using EnvManager.Core.Environment;

namespace EnvManager.App.Views;

/// <summary>导入预览:展示文档与当前注册的差异,选择冲突策略后产出变更列表。</summary>
public partial class ImportPreviewDialog : System.Windows.Window
{
    private readonly IReadOnlyList<EnvVarEntry> _docVars;
    private readonly IReadOnlyList<EnvVarEntry> _liveVars;
    private bool _initialized;

    public ImportPreviewDialog(IReadOnlyList<EnvVarEntry> docVars, IReadOnlyList<EnvVarEntry> liveVars)
    {
        _docVars = docVars;
        _liveVars = liveVars;
        InitializeComponent();
        Rebuild(ImportStrategy.PathMerge);
        _initialized = true;
    }

    /// <summary>确认后待执行的变更(按当前策略)。</summary>
    public List<EnvChange> Changes { get; private set; } = [];

    private void OnStrategyChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (!_initialized)
        {
            return;
        }

        Rebuild(RadioSkip.IsChecked == true ? ImportStrategy.Skip
            : RadioOverwrite.IsChecked == true ? ImportStrategy.Overwrite
            : RadioDraft.IsChecked == true ? ImportStrategy.Draft
            : ImportStrategy.PathMerge);
    }

    private void Rebuild(ImportStrategy strategy)
    {
        var plan = ConfigImportPlanner.Plan(_docVars, _liveVars, strategy == ImportStrategy.Draft ? ImportStrategy.PathMerge : strategy);
        // 草稿模式:仅展示差异,不产出可执行变更
        Changes = strategy == ImportStrategy.Draft
            ? []
            : plan.Where(p => p.Change is not null).Select(p => p.Change!).ToList();

        var rows = new List<PreviewRow>();
        foreach (var item in plan)
        {
            if (item.Action == ImportAction.NoChange)
            {
                continue;
            }

            rows.Add(new PreviewRow
            {
                ActionText = UiResources.T(item.Action switch
                {
                    ImportAction.Create => "actCreate",
                    ImportAction.Update => "actUpdate",
                    ImportAction.PathMerge => "actMerge",
                    _ => "actSkipped",
                }),
                ActionBrush = (System.Windows.Media.Brush)FindResource(item.Action switch
                {
                    ImportAction.Create => "SuccessBrush",
                    ImportAction.Update => "WarningBrush",
                    ImportAction.PathMerge => "AccentBrush",
                    _ => "MutedBrush",
                }),
                Name = item.Doc.Name,
                ScopeDisplay = UiResources.T(item.Doc.Scope == EnvVarScope.User ? "vbUser" : "vbSystem")
                    + " · " + item.Doc.KindDisplayName,
                HasOld = item.Live is not null,
                OldText = item.Live is null ? "" : "− " + ClipText(item.Live.Value),
                NewText = "+ " + ClipText(item.TargetValue ?? item.Doc.RawValue),
            });
        }

        Items.ItemsSource = rows;
        SummaryText.Text = string.Format(UiResources.T("impSummary"),
            plan.Count(p => p.Action == ImportAction.Create),
            plan.Count(p => p.Action == ImportAction.Update),
            plan.Count(p => p.Action == ImportAction.PathMerge),
            plan.Count(p => p.Action == ImportAction.NoChange),
            plan.Count(p => p.Action == ImportAction.Skipped));
        ApplyButton.IsEnabled = Changes.Count > 0;
    }

    private static string ClipText(string s) => s.Length <= 160 ? s : s[..160] + "…";

    private void OnApply(object sender, System.Windows.RoutedEventArgs e) => DialogResult = Changes.Count > 0;

    private void OnCancel(object sender, System.Windows.RoutedEventArgs e) => DialogResult = false;

    /// <summary>差异预览行。</summary>
    public sealed class PreviewRow
    {
        public string ActionText { get; init; } = "";
        public System.Windows.Media.Brush ActionBrush { get; init; } = System.Windows.Media.Brushes.Gray;
        public string Name { get; init; } = "";
        public string ScopeDisplay { get; init; } = "";
        public bool HasOld { get; init; }
        public string OldText { get; init; } = "";
        public string NewText { get; init; } = "";
    }
}
