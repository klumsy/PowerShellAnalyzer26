using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultsSnapshotWindow : Window
{
    private CancellationTokenSource? _comparisonRequest;
    private readonly IWorkspacePathPicker? _picker;
    private readonly Func<string, CancellationToken, Task<ResultSnapshot>>? _readSnapshot;
    private readonly ResultSnapshot? _baseline;
    private readonly string? _path;
    private readonly MainWindowViewModel? _liveResultsOwner;

    public ResultsSnapshotWindow()
    {
        InitializeComponent();
        ConfigureSnapshotSearch();
    }

    internal ResultsSnapshotWindow(string path, ResultSnapshot snapshot, IWorkspacePathPicker picker,
        Func<string, CancellationToken, Task<ResultSnapshot>> readSnapshot, MainWindowViewModel? liveResultsOwner = null) : this()
    {
        _baseline = snapshot;
        _path = path;
        _picker = picker;
        _readSnapshot = readSnapshot;
        _liveResultsOwner = liveResultsOwner;
        Closed += (_, _) => _comparisonRequest?.Cancel();
        SnapshotTitle.Text = Path.GetFileName(path);
        SnapshotSummary.Text = DescribeSnapshot(snapshot);
        SnapshotCompare.IsVisible = true;
        SnapshotCompare.IsEnabled = true;
        SnapshotCompareLive.DataContext = liveResultsOwner;
        SnapshotCompareLive.IsVisible = liveResultsOwner is not null;
        BindSnapshot(snapshot);
    }

    internal ResultsSnapshotWindow(string runspaceName, ResultSnapshot snapshot, string query) : this()
    {
        Title = "Search Stored Results";
        SnapshotTitle.Text = $"Stored results from {runspaceName}";
        SnapshotSummary.Text = DescribeSnapshot(snapshot);
        BindSnapshot(snapshot);
        Opened += (_, _) => OpenSnapshotSearch(query);
    }

    internal ResultsSnapshotWindow(OutputHistoryComparisonViewModel.SnapshotInspection capture) : this()
    {
        Title = capture.Path.Length > 1 ? "Captured Results Field" : "Captured Results Row";
        SnapshotTitle.Text = capture.Label;
        ToolTip.SetTip(SnapshotTitle, capture.Label);
        SnapshotSummary.Text = DescribeSnapshot(capture.Snapshot);
        BindSnapshot(capture.Snapshot);
        if (SnapshotGrid.Source is not HierarchicalTreeDataGridSource<ResultSnapshotNode> source || source.RowSelection is not { } selection)
            return;
        var target = new IndexPath(capture.Path.ToArray());
        if (!source.TryGetModelAt(target, out var node)) return;
        for (var depth = 1; depth <= target.Count; depth++) source.Expand(target.Slice(0, depth));
        selection.SelectedIndex = target;
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || selection.SelectedIndex != target) return;
            if (source.Rows.ModelIndexToRowIndex(target) is >= 0 and var index &&
                SnapshotGrid.RowsPresenter?.BringIntoView(index) is TreeDataGridRow row &&
                ReferenceEquals(row.Model, node) && ReferenceEquals(selection.SelectedItem, node))
                row.TryGetCell(0)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    internal ResultsSnapshotWindow(string label, string runspaceName, InspectorPropertiesCapture capture) : this()
    {
        Title = "Properties Capture";
        Width = 680;
        SnapshotTitle.Text = label;
        ToolTip.SetTip(SnapshotTitle, label);
        SnapshotSummary.Text = $"{runspaceName}  |  Read-only capture  |  {capture.Snapshot.CapturedAt.ToLocalTime():g}";
        SnapshotNotice.Text = "Only values already captured in Properties are shown. Some items were unread, redacted, or outside the capture limits.";
        AutomationProperties.SetName(SnapshotGrid, "Captured Properties hierarchy");
        AutomationProperties.SetName(SnapshotFind, "Find in captured Properties");
        AutomationProperties.SetName(SnapshotCopyPath, "Copy captured property path");
        _snapshotPathOverride = node => capture.Paths.GetValueOrDefault(node);
        BindSnapshot(capture.Snapshot);
    }

    private static string DescribeSnapshot(ResultSnapshot snapshot) =>
        $"Read-only  |  {snapshot.Roots.Count:N0} of {snapshot.OutputCount:N0} outputs  |  {snapshot.CapturedAt.ToLocalTime():g}";

    internal ResultsSnapshotWindow(string itemName, string runspaceName, ProviderValueKind kind, ResultSnapshot snapshot) : this()
    {
        Title = kind is ProviderValueKind.Alias or ProviderValueKind.Function ? "Provider Definition" : "Provider Value";
        SnapshotTitle.Text = itemName;
        ToolTip.SetTip(SnapshotTitle, itemName);
        SnapshotSummary.Text = $"{kind}  |  {runspaceName}  |  Read-only capture";
        AutomationProperties.SetName(SnapshotGrid, "Captured provider value");
        if (snapshot.Roots is [{ Kind: not (ResultSnapshotKind.Record or ResultSnapshotKind.Sequence or ResultSnapshotKind.Dictionary) } root])
        {
            SnapshotGridFrame.IsVisible = false;
            SnapshotLayout.RowDefinitions[2].Height = new GridLength(0);
            SnapshotLayout.RowDefinitions[3].Height = new GridLength(1, GridUnitType.Star);
            SnapshotNotice.IsVisible = snapshot.HasOmissions;
            SnapshotSelection.Text = $"{root.Name}  |  {root.TypeName}";
            SnapshotValue.Text = root.Text;
            if (kind == ProviderValueKind.Function)
                SnapshotValue.TextWrapping = TextWrapping.NoWrap;
            else
            {
                Width = 640;
                Height = 330;
            }
            return;
        }

        Height = 505;
        BindSnapshot(snapshot, searchable: false);
    }

    private void BindSnapshot(ResultSnapshot snapshot, bool searchable = true)
    {
        _searchableSnapshot = searchable ? snapshot : null;
        SnapshotFind.IsVisible = searchable;
        SnapshotCopyPath.IsVisible = searchable;
        SnapshotNotice.IsVisible = snapshot.HasOmissions || snapshot.OutputIncomplete;
        if (snapshot.OutputIncomplete)
            SnapshotNotice.Text = "The pipeline stopped or reported errors. Only observed results are shown." +
                (snapshot.HasOmissions ? " Some captured values are also unavailable." : "");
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
            _snapshotSelectedPath = row is null || !searchable ? null : _snapshotPathOverride is { } path
                ? path(row) : ResultSnapshotSearch.GetPath(snapshot, selection.SelectedIndex.ToArray());
            SnapshotCopyPath.IsEnabled = _snapshotSelectedPath is not null;
            SnapshotSelection.Text = row is null ? "Selected value" : $"{_snapshotSelectedPath ?? row.Name}  |  {row.TypeName}  |  {row.Kind}" +
                (row.KeyTypeName is { Length: > 0 } keyType ? $"  |  {keyType} key" : "");
            SnapshotValue.Text = row?.Text;
        };
        if (snapshot.Roots.Count == 1 && snapshot.Roots[0].Children.Count > 0)
            source.Expand(0);
        if (snapshot.Roots.Count > 0)
            selection.SelectedIndex = new IndexPath(0);
        Closed += (_, _) => source.Dispose();
    }

    private static TextColumn<ResultSnapshotNode, string> Column(string title,
        System.Linq.Expressions.Expression<Func<ResultSnapshotNode, string?>> text, double width, double minWidth) =>
        new(title, text, width: new GridLength(width, GridUnitType.Star),
            options: new TextColumnOptions<ResultSnapshotNode> { MinWidth = new GridLength(minWidth), IsTextSearchEnabled = true });

    private async void OnCompareClick(object? sender, RoutedEventArgs e)
    {
        if (_picker is null || _readSnapshot is null || _baseline is null || _path is null)
            return;
        await RunComparisonAsync(async (token, isCurrent) =>
        {
            var candidate = await _picker.PickResultsSnapshotPathAsync(this, null);
            if (candidate is null || !isCurrent()) return;
            var snapshot = await _readSnapshot(candidate, token);
            if (!isCurrent()) return;

            using var comparison = new OutputHistoryComparisonViewModel(_path, _baseline, candidate, snapshot);
            await KeyboardDialog.ShowAsync<object?>(this, new OutputHistoryComparisonWindow { DataContext = comparison });
        }, SnapshotCompare);
    }

    private async void OnCompareLiveClick(object? sender, RoutedEventArgs e)
    {
        if (_liveResultsOwner is not { CanCompareCurrentResults: true } owner || _baseline is null || _path is null)
            return;
        await RunComparisonAsync(async (token, isCurrent) =>
        {
            var current = await owner.CaptureLiveResultsForComparisonAsync(token);
            if (!isCurrent()) return;
            if (current is null)
            {
                SnapshotCompareNotice.Text = "The runspace changed before capture. Select an idle runspace with results and try again.";
                SnapshotCompareNotice.IsVisible = true;
                return;
            }
            OutputHistoryComparisonWindow.ShowLiveComparison(this, _path, _baseline, current);
        }, SnapshotCompareLive);
    }

    private async Task RunComparisonAsync(Func<CancellationToken, Func<bool>, Task> compare, Button initiatingButton)
    {
        if (!IsVisible || _comparisonRequest is not null) return;

        using var request = new CancellationTokenSource();
        _comparisonRequest = request;
        SnapshotCompare.IsEnabled = false;
        SnapshotCompareNotice.IsVisible = false;
        try
        {
            await compare(request.Token, IsCurrent);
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
                if (ReferenceEquals(initiatingButton, SnapshotCompare) || IsActive) initiatingButton.Focus();
            }
        }

        bool IsCurrent() => IsVisible && !request.IsCancellationRequested;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
