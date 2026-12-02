using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultsSnapshotWindow : Window
{
    public ResultsSnapshotWindow() => InitializeComponent();

    internal ResultsSnapshotWindow(string fileName, ResultSnapshot snapshot) : this()
    {
        SnapshotTitle.Text = fileName;
        SnapshotSummary.Text = $"Read-only  |  {snapshot.Roots.Count:N0} of {snapshot.OutputCount:N0} outputs  |  {snapshot.CapturedAt.ToLocalTime():g}";
        SnapshotNotice.IsVisible = snapshot.HasOmissions;

        var source = new HierarchicalTreeDataGridSource<ResultSnapshotNode>(snapshot.Roots);
        source.Columns.Add(new HierarchicalExpanderColumn<ResultSnapshotNode>(
            Column("Index / key / property", row => row.Name, 1.15, 135), row => row.Children));
        source.Columns.Add(Column("Type", row => row.TypeName, 0.8, 95));
        source.Columns.Add(Column("Contents", row => row.Text, 1.45, 130));
        SnapshotGrid.Source = source;
        var selection = source.RowSelection!;
        selection.SelectionChanged += (_, _) =>
        {
            var row = selection.SelectedItem;
            SnapshotSelection.Text = row is null ? "Selected value" : $"{row.Name}  |  {row.TypeName}  |  {row.Kind}" +
                (row.KeyTypeName is { Length: > 0 } keyType ? $"  |  {keyType} key" : "");
            SnapshotValue.Text = row?.Text;
        };
        if (snapshot.Roots.Count == 1 && snapshot.Roots[0].Children.Count > 0)
            source.Expand(0);
        if (snapshot.Roots.Count > 0)
            selection.SelectedIndex = new IndexPath(0);
    }

    private static TextColumn<ResultSnapshotNode, string> Column(string title,
        System.Linq.Expressions.Expression<Func<ResultSnapshotNode, string?>> text, double width, double minWidth) =>
        new(title, text, width: new GridLength(width, GridUnitType.Star),
            options: new TextColumnOptions<ResultSnapshotNode> { MinWidth = new GridLength(minWidth), IsTextSearchEnabled = true });

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
