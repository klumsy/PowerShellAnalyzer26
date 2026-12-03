using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private ResultsFindSession? _resultsFind;
    private CancellationTokenSource? _resultsFindScan;
    private ResultsFindCapture? _resultsFindCapture;
    private ResultsFindMatch[] _resultsFindMatches = [];
    private int _resultsFindPosition = -1;
    private long _resultsFindReveal;

    private void ConfigureResultsFind()
    {
        ResultsFindInput.TextChanged += (_, _) => RefreshResultsFind();
        ResultsFindControls.AddHandler(KeyDownEvent, OnResultsFindKeyDown, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => CloseResultsFind(restoreFocus: false);
    }

    internal bool TryFocusResultsFind()
    {
        if (_trackedRunspace is not { } runspace ||
            runspace.SelectedWorkspaceTab != RunspaceWorkspaceTab.ResultsExplorer || runspace.IsTraceResultsMode)
        {
            return false;
        }

        var grid = runspace.ShowGroupedResults ? ResultsTreeGrid : HierarchicalResultsTreeGrid;
        if (!grid.IsEffectivelyVisible || !(grid.IsKeyboardFocusWithin || ResultsFindControls.IsKeyboardFocusWithin))
        {
            return false;
        }

        OpenResultsFind(runspace, grid);
        return true;
    }

    private void OpenResultsFind(RunspaceTabViewModel runspace, TreeDataGrid grid)
    {
        if (_resultsFind is null)
        {
            _resultsFind = new(runspace, grid, runspace.ResultHistory);
            ResultsFindStored.IsVisible = ReferenceEquals(grid, HierarchicalResultsTreeGrid);
            ResultsFindSummarySlot.IsVisible = false;
            ResultsFindControls.IsVisible = true;
            UpdateResultsFindStatus("");
        }

        ResultsFindInput.Focus(NavigationMethod.Tab);
        ResultsFindInput.SelectAll();
    }

    private void UpdateResultsFindContext(string? property)
    {
        if (_resultsFind is not { } find)
        {
            return;
        }
        if (!IsCurrentResultsFind(find))
        {
            CloseResultsFind(restoreFocus: false);
        }
        else if (ReferenceEquals(find.Grid, ResultsTreeGrid) ? property == nameof(RunspaceTabViewModel.GroupedResultsTreeSource) :
            property is nameof(RunspaceTabViewModel.HierarchicalResultsTreeSource) or nameof(RunspaceTabViewModel.HierarchyFindRevision))
        {
            RefreshResultsFind();
        }
    }

    private void RefreshResultsFind()
    {
        _resultsFindScan?.Cancel();
        _resultsFindScan = null;
        _resultsFindCapture = null;
        _resultsFindMatches = [];
        _resultsFindPosition = -1;
        if (_resultsFind is not { } find || ResultsFindInput.Text is not { } query || string.IsNullOrWhiteSpace(query))
        {
            UpdateResultsFindStatus("");
            return;
        }

        UpdateResultsFindStatus("Finding...");
        var scan = _resultsFindScan = new CancellationTokenSource();
        _ = ScanResultsAsync(find, query, scan);
    }

    private async Task ScanResultsAsync(ResultsFindSession find, string query, CancellationTokenSource scan)
    {
        using (scan)
        {
            var token = scan.Token;
            try
            {
                // Let a source binding settle and coalesce changes from the same publication.
                await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, token);
                if (!IsCurrentResultsFind(find) || !ReferenceEquals(_resultsFindScan, scan))
                {
                    return;
                }
                if (find.Grid.Source is not { } source)
                {
                    UpdateResultsFindStatus("No matches");
                    return;
                }

                var capture = new ResultsFindCapture(find, source, find.Runspace.HierarchyFindRevision);
                var snapshot = new List<ResultsFindRow>();
                foreach (var row in EnumerateCapturedResultRows(source))
                {
                    snapshot.Add(row);
                    if (snapshot.Count % 256 == 0)
                    {
                        // Snapshot on the UI thread in batches; neither a walk nor a query opens a lazy node.
                        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, token);
                        if (!IsCurrentResultsFindCapture(capture))
                        {
                            return;
                        }
                    }
                }

                var matches = await Task.Run(() =>
                {
                    var found = new List<ResultsFindMatch>();
                    foreach (var row in snapshot)
                    {
                        token.ThrowIfCancellationRequested();
                        var column = Array.FindIndex(row.Cells, cell => cell.Contains(query, StringComparison.OrdinalIgnoreCase));
                        if (column >= 0)
                        {
                            found.Add(new(row.Path, row.Model, column));
                        }
                    }
                    return found.ToArray();
                }, token);
                if (ReferenceEquals(_resultsFindScan, scan) && IsCurrentResultsFindCapture(capture))
                {
                    _resultsFindCapture = capture;
                    _resultsFindMatches = matches;
                    UpdateResultsFindStatus(matches.Length switch { 0 => "No matches", 1 => "1 match", _ => $"{matches.Length} matches" });
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            finally
            {
                if (ReferenceEquals(_resultsFindScan, scan))
                {
                    _resultsFindScan = null;
                }
            }
        }
    }

    private static IEnumerable<ResultsFindRow> EnumerateCapturedResultRows(ITreeDataGridSource source)
    {
        var columns = source.Columns.Select(column => column.Tag as string ?? "").ToArray();
        return Walk(source.Items, default);

        IEnumerable<ResultsFindRow> Walk(IEnumerable<object> nodes, IndexPath parent)
        {
            var i = 0;
            foreach (var node in nodes)
            {
                var path = parent.Append(i++);
                switch (node)
                {
                    case ResultTreeNodeViewModel { Row: { } leaf }:
                        yield return new(path, node, columns.Select(column => leaf[column]).ToArray());
                        break;
                    case ResultTreeNodeViewModel group:
                        foreach (var child in Walk(group.Children, path))
                        {
                            yield return child;
                        }
                        break;
                    case HierarchicalResultNodeViewModel { IsPlaceholder: false, IsContinuation: false } item:
                        yield return new(path, item, item.UsesKeyValueLayout ? [item.Name, item.Contents] : [item.Name, item.TypeName, item.Contents]);
                        foreach (var child in Walk(item.Children, path))
                        {
                            yield return child;
                        }
                        break;
                }
            }
        }
    }

    private void MoveToResultsFindMatch(bool forward)
    {
        if (_resultsFindCapture is not { } capture || !IsCurrentResultsFindCapture(capture) || _resultsFindMatches.Length == 0 ||
            capture.Find.Grid is not { Rows: { } rows, RowSelection: { } selection } grid ||
            TopLevel.GetTopLevel(this)?.FocusManager is not { } focus)
        {
            return;
        }

        var count = _resultsFindMatches.Length;
        var position = _resultsFindPosition == -1 ? (forward ? 0 : count - 1) :
            (_resultsFindPosition + (forward ? 1 : count - 1)) % count;
        var match = _resultsFindMatches[position];
        var selected = selection.SelectedIndex;
        var owner = focus.GetFocusedElement();
        var selectionChanged = false;
        void ObserveSelection(object? sender, EventArgs e) => selectionChanged = true;
        selection.SelectionChanged += ObserveSelection;
        try
        {
            if (grid.QueryCancelSelection() || !OwnsReveal())
            {
                return;
            }

            for (var depth = 1; depth < match.Path.Count; depth++)
            {
                var ancestor = match.Path.Slice(0, depth);
                if (capture.Source is HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> grouped)
                {
                    grouped.Expand(ancestor);
                }
                else if (capture.Source is HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> hierarchy)
                {
                    hierarchy.Expand(ancestor);
                }
                if (!OwnsReveal())
                {
                    return;
                }
            }

            var row = rows.ModelIndexToRowIndex(match.Path);
            if (row < 0)
            {
                return;
            }
            grid.RowsPresenter?.BringIntoView(row);
            if (!OwnsReveal())
            {
                return;
            }
            RevealResultsFindColumn(grid, match.Column);
            if (OwnsReveal() && rows.ModelIndexToRowIndex(match.Path) == row)
            {
                selection.SelectedIndex = match.Path;
                if (ReferenceEquals(_resultsFindCapture, capture) && IsCurrentResultsFindCapture(capture) &&
                    ReferenceEquals(selection.SelectedItem, match.Model))
                {
                    _resultsFindPosition = position;
                    UpdateResultsFindStatus($"{position + 1} / {count}");
                    var reveal = ++_resultsFindReveal;
                    var offset = grid.Scroll?.Offset;
                    // A newly expanded group can add a row before the scroll extent is updated.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (OwnsScroll() && rows.ModelIndexToRowIndex(match.Path) is >= 0 and var currentRow)
                        {
                            grid.RowsPresenter?.BringIntoView(currentRow);
                            if (OwnsMatch())
                            {
                                RevealResultsFindColumn(grid, match.Column);
                            }
                        }
                    }, DispatcherPriority.Loaded);

                    bool OwnsScroll() => OwnsMatch() && grid.Scroll?.Offset == offset;
                    bool OwnsMatch() => reveal == _resultsFindReveal && ReferenceEquals(focus.GetFocusedElement(), owner) &&
                        ReferenceEquals(_resultsFindCapture, capture) && IsCurrentResultsFindCapture(capture) &&
                        ReferenceEquals(grid.Rows, rows) && ReferenceEquals(grid.RowSelection, selection) &&
                        ReferenceEquals(selection.SelectedItem, match.Model);
                }
            }
        }
        finally
        {
            selection.SelectionChanged -= ObserveSelection;
        }

        bool OwnsReveal() => !selectionChanged && ReferenceEquals(focus.GetFocusedElement(), owner) &&
            IsCurrentResultsFindCapture(capture) && ReferenceEquals(_resultsFindCapture, capture) &&
            ReferenceEquals(grid.Rows, rows) && ReferenceEquals(grid.RowSelection, selection) && selection.SelectedIndex == selected &&
            IsCapturedMatch(capture.Source, match);
    }

    private static void RevealResultsFindColumn(TreeDataGrid grid, int index)
    {
        if (grid.Scroll is not ScrollViewer scroll || scroll.Viewport.Width <= 0 || grid.Columns is not { } columns || index >= columns.Count)
        {
            return;
        }

        // Realizing an offscreen row may scroll its full bounds horizontally. Adjust the real viewport after that step.
        var left = 0d;
        for (var i = 0; i < index; i++)
        {
            left += columns[i].ActualWidth;
        }
        var width = columns[index].ActualWidth;
        if (!double.IsFinite(left) || !double.IsFinite(width) || width <= 0)
        {
            return;
        }

        var offset = scroll.Offset;
        var end = left + width;
        if (left < offset.X || end > offset.X + scroll.Viewport.Width)
        {
            var target = left < offset.X || width >= scroll.Viewport.Width ? left : end - scroll.Viewport.Width;
            scroll.Offset = new Vector(target, offset.Y);
        }
    }

    private static bool IsCapturedMatch(ITreeDataGridSource source, ResultsFindMatch match) => source switch
    {
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> grouped =>
            grouped.TryGetModelAt(match.Path, out var node) && ReferenceEquals(node, match.Model),
        HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> hierarchy =>
            hierarchy.TryGetModelAt(match.Path, out var node) && ReferenceEquals(node, match.Model),
        _ => false,
    };

    private bool IsCurrentResultsFind(ResultsFindSession find) => ReferenceEquals(_resultsFind, find) &&
        ReferenceEquals(_trackedRunspace, find.Runspace) && ReferenceEquals(_viewModel?.SelectedRunspace, find.Runspace) &&
        ReferenceEquals(find.Runspace.ResultHistory, find.History) && find.Runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
        (ReferenceEquals(find.Grid, ResultsTreeGrid) ? find.Runspace.ShowGroupedResults : find.Runspace.ShowHierarchicalResults);

    private bool IsCurrentResultsFindCapture(ResultsFindCapture capture) => IsCurrentResultsFind(capture.Find) &&
        ReferenceEquals(capture.Find.Grid.Source, capture.Source) && (ReferenceEquals(capture.Find.Grid, ResultsTreeGrid)
            ? ReferenceEquals(capture.Find.Runspace.GroupedResultsTreeSource, capture.Source)
            : ReferenceEquals(capture.Find.Runspace.HierarchicalResultsTreeSource, capture.Source) &&
                capture.Revision == capture.Find.Runspace.HierarchyFindRevision);

    private void CloseResultsFind(bool restoreFocus)
    {
        if (_resultsFind is not { } find)
        {
            return;
        }
        var canRestore = restoreFocus && IsCurrentResultsFind(find);
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var oldFocus = focus?.GetFocusedElement();
        var source = find.Grid.Source;
        var match = _resultsFindCapture is { } capture && IsCurrentResultsFindCapture(capture) && _resultsFindPosition >= 0
            ? _resultsFindMatches[_resultsFindPosition] : null;
        _resultsFind = null;
        ResultsFindControls.IsVisible = false;
        ResultsFindSummarySlot.IsVisible = true;
        ResultsFindInput.Clear();
        RefreshResultsFind();
        var newFocus = focus?.GetFocusedElement();
        if (canRestore && find.Grid.IsEffectivelyVisible && ReferenceEquals(_trackedRunspace, find.Runspace) &&
            ReferenceEquals(find.Grid.Source, source) && (newFocus is null || ReferenceEquals(newFocus, oldFocus)))
        {
            if (match is not null && ReferenceEquals(find.Grid.RowSelection?.SelectedItem, match.Model) &&
                find.Grid.Rows?.ModelIndexToRowIndex(match.Path) is >= 0 and var row &&
                find.Grid.TryGetRow(row)?.TryGetCell(match.Column)?.Focus(NavigationMethod.Tab) == true)
            {
                return;
            }
            find.Grid.Focus(NavigationMethod.Tab);
        }
    }

    private void UpdateResultsFindStatus(string text)
    {
        ResultsFindCount.Text = text;
        ResultsFindPrevious.IsEnabled = ResultsFindNext.IsEnabled = _resultsFindMatches.Length > 0;
    }

    private void OnResultsFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            CloseResultsFind(restoreFocus: true);
        }
        else if (ResultsFindInput.IsFocused && e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            e.Handled = true;
            MoveToResultsFindMatch(forward: e.KeyModifiers == KeyModifiers.None);
        }
    }

    private void OnResultsFindPrevious(object? sender, RoutedEventArgs e) => MoveToResultsFindMatch(forward: false);
    private void OnResultsFindNext(object? sender, RoutedEventArgs e) => MoveToResultsFindMatch(forward: true);
    private void OnResultsFindClose(object? sender, RoutedEventArgs e) => CloseResultsFind(restoreFocus: true);
    private async void OnResultsFindStored(object? sender, RoutedEventArgs e)
    {
        if (_resultsFind is { } find && IsCurrentResultsFind(find) && TopLevel.GetTopLevel(this) is MainWindow owner)
            await owner.OpenStoredResultsSearchAsync(find.Runspace, ResultsFindInput.Text ?? "");
    }

    private sealed record ResultsFindSession(RunspaceTabViewModel Runspace, TreeDataGrid Grid, CancellationTokenSource History);
    private sealed record ResultsFindCapture(ResultsFindSession Find, ITreeDataGridSource Source, long Revision);
    private sealed record ResultsFindRow(IndexPath Path, object Model, string[] Cells);
    private sealed record ResultsFindMatch(IndexPath Path, object Model, int Column);
}
