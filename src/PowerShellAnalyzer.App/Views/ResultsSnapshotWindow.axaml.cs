using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultsSnapshotWindow : Window
{
    private CancellationTokenSource? _comparisonRequest;
    private readonly IWorkspacePathPicker? _picker;
    private readonly Func<string, CancellationToken, Task<ResultSnapshot>>? _readSnapshot;
    private readonly ResultSnapshot? _baseline;
    private readonly string? _path;

    public ResultsSnapshotWindow() => InitializeComponent();

    internal ResultsSnapshotWindow(string path, ResultSnapshot snapshot, IWorkspacePathPicker picker,
        Func<string, CancellationToken, Task<ResultSnapshot>> readSnapshot) : this()
    {
        _baseline = snapshot;
        _path = path;
        _picker = picker;
        _readSnapshot = readSnapshot;
        Closed += (_, _) => _comparisonRequest?.Cancel();
        SnapshotTitle.Text = Path.GetFileName(path);
        SnapshotSummary.Text = $"Read-only  |  {snapshot.Roots.Count:N0} of {snapshot.OutputCount:N0} outputs  |  {snapshot.CapturedAt.ToLocalTime():g}";
        SnapshotNotice.IsVisible = snapshot.HasOmissions;
        SnapshotCompare.IsEnabled = true;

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

    private async void OnCompareClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || _comparisonRequest is not null || _picker is null || _readSnapshot is null || _baseline is null || _path is null)
            return;

        using var request = new CancellationTokenSource();
        _comparisonRequest = request;
        SnapshotCompare.IsEnabled = false;
        SnapshotCompareNotice.IsVisible = false;
        try
        {
            var candidate = await _picker.PickResultsSnapshotPathAsync(this, null);
            if (candidate is null || !IsCurrent()) return;
            var snapshot = await _readSnapshot(candidate, request.Token);
            if (!IsCurrent()) return;

            using var comparison = new OutputHistoryComparisonViewModel(_path, _baseline, candidate, snapshot);
            await new OutputHistoryComparisonWindow { DataContext = comparison }.ShowDialog(this);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or
            UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (IsCurrent())
            {
                SnapshotCompareNotice.Text = $"Could not compare the snapshot. {error.Message}";
                SnapshotCompareNotice.IsVisible = true;
            }
        }
        finally
        {
            _comparisonRequest = null;
            if (IsVisible)
            {
                SnapshotCompare.IsEnabled = true;
                SnapshotCompare.Focus();
            }
        }

        bool IsCurrent() => IsVisible && !request.IsCancellationRequested;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
