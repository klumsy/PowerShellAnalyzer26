using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultsSnapshotWindow
{
    private ResultSnapshot? _searchableSnapshot;
    private Func<ResultSnapshotNode, string?>? _snapshotPathOverride;
    private string? _snapshotSelectedPath;
    private CancellationTokenSource? _snapshotSearchRequest;
    private IReadOnlyList<ResultSnapshotSearchHit> _snapshotSearchHits = [];
    private int _snapshotSearchPosition = -1;
    private long _snapshotRevealRevision;

    private void ConfigureSnapshotSearch()
    {
        SnapshotSearchInput.TextChanged += (_, _) => RefreshSnapshotSearch();
        SnapshotSearchField.SelectionChanged += (_, _) => RefreshSnapshotSearch();
        AddHandler(KeyDownEvent, OnSnapshotSearchKeyDown, RoutingStrategies.Tunnel);
        Closed += (_, _) => _snapshotSearchRequest?.Cancel();
    }

    private void OpenSnapshotSearch(string? query = null)
    {
        if (_searchableSnapshot is null) return;
        var wasVisible = SnapshotSearchBar.IsVisible;
        SnapshotSearchBar.IsVisible = true;
        if (query is not null && query != SnapshotSearchInput.Text) SnapshotSearchInput.Text = query;
        else if (!wasVisible) RefreshSnapshotSearch();
        SnapshotSearchInput.Focus();
        SnapshotSearchInput.SelectAll();
    }

    private void CloseSnapshotSearch()
    {
        SnapshotSearchBar.IsVisible = false;
        RefreshSnapshotSearch();
        SnapshotGrid.Focus(NavigationMethod.Tab);
    }

    private void RefreshSnapshotSearch()
    {
        _snapshotSearchRequest?.Cancel();
        _snapshotSearchRequest = null;
        _snapshotSearchHits = [];
        _snapshotSearchPosition = -1;
        _snapshotRevealRevision++;
        if (!SnapshotSearchBar.IsVisible || _searchableSnapshot is not { } snapshot ||
            SnapshotSearchInput.Text?.Trim() is not { Length: > 0 } query)
        {
            UpdateSnapshotSearchStatus("");
            return;
        }

        UpdateSnapshotSearchStatus("Finding...");
        var field = (ResultSnapshotSearchField)Math.Max(0, SnapshotSearchField.SelectedIndex);
        var request = _snapshotSearchRequest = new CancellationTokenSource();
        _ = FindAsync();

        async Task FindAsync()
        {
            using (request)
            {
                try
                {
                    await Task.Delay(100, request.Token);
                    var hits = await Task.Run(() => ResultSnapshotSearch.Find(snapshot, query, field, request.Token, _snapshotPathOverride), request.Token);
                    if (!ReferenceEquals(_snapshotSearchRequest, request) || !SnapshotSearchBar.IsVisible || !IsVisible) return;
                    _snapshotSearchHits = hits;
                    UpdateSnapshotSearchStatus(hits.Count switch { 0 => "No matches", 1 => "1 match", _ => $"{hits.Count:N0} matches" });
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                finally
                {
                    if (ReferenceEquals(_snapshotSearchRequest, request)) _snapshotSearchRequest = null;
                }
            }
        }
    }

    private void MoveToSnapshotMatch(bool forward)
    {
        var previousRevision = _snapshotRevealRevision;
        if (_snapshotSearchHits.Count == 0 || SnapshotGrid.Source is not HierarchicalTreeDataGridSource<ResultSnapshotNode> source ||
            source.RowSelection is not { } selection || SnapshotGrid.QueryCancelSelection() ||
            previousRevision != _snapshotRevealRevision || !IsVisible) return;

        var count = _snapshotSearchHits.Count;
        var position = _snapshotSearchPosition < 0 ? (forward ? 0 : count - 1) :
            (_snapshotSearchPosition + (forward ? 1 : count - 1)) % count;
        var hit = _snapshotSearchHits[position];
        var path = new IndexPath(hit.Indexes);
        var revision = ++_snapshotRevealRevision;
        for (var depth = 1; depth < path.Count; depth++)
        {
            source.Expand(path.Slice(0, depth));
            if (!IsVisible || revision != _snapshotRevealRevision) return;
        }
        selection.SelectedIndex = path;
        if (!ReferenceEquals(selection.SelectedItem, hit.Node)) return;

        _snapshotSearchPosition = position;
        UpdateSnapshotSearchStatus($"{position + 1:N0} / {count:N0}");
        RevealRow();
        var focus = FocusManager?.GetFocusedElement();
        var offset = SnapshotGrid.Scroll?.Offset;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && revision == _snapshotRevealRevision && ReferenceEquals(source, SnapshotGrid.Source) &&
                ReferenceEquals(focus, FocusManager?.GetFocusedElement()) && SnapshotGrid.Scroll?.Offset == offset &&
                selection.SelectedIndex == path) RevealRow();
        }, DispatcherPriority.Loaded);

        void RevealRow()
        {
            if (source.Rows.ModelIndexToRowIndex(path) is >= 0 and var row) SnapshotGrid.RowsPresenter?.BringIntoView(row);
        }
    }

    private void UpdateSnapshotSearchStatus(string text)
    {
        SnapshotSearchStatus.Text = text;
        SnapshotFindPrevious.IsEnabled = SnapshotFindNext.IsEnabled = _snapshotSearchHits.Count != 0;
    }

    private void OnSnapshotSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_searchableSnapshot is null || SnapshotSearchField.IsDropDownOpen) return;
        if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            e.Handled = true;
            OpenSnapshotSearch();
        }
        else if (SnapshotSearchBar.IsVisible && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            CloseSnapshotSearch();
        }
        else if (SnapshotSearchBar.IsVisible && (e.Key == Key.F3 || e.Key == Key.Enter && SnapshotSearchInput.IsFocused) &&
            e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            e.Handled = true;
            MoveToSnapshotMatch(forward: e.KeyModifiers == KeyModifiers.None);
        }
    }

    private async void OnSnapshotCopyPath(object? sender, RoutedEventArgs e)
    {
        if (_snapshotSelectedPath is { } path && Clipboard is { } clipboard)
            await clipboard.SetTextAsync(path);
    }

    private void OnSnapshotSearchOpen(object? sender, RoutedEventArgs e) => OpenSnapshotSearch();
    private void OnSnapshotSearchClose(object? sender, RoutedEventArgs e) => CloseSnapshotSearch();
    private void OnSnapshotSearchPrevious(object? sender, RoutedEventArgs e) => MoveToSnapshotMatch(forward: false);
    private void OnSnapshotSearchNext(object? sender, RoutedEventArgs e) => MoveToSnapshotMatch(forward: true);
}
