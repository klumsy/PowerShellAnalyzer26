using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OutputHistoryComparisonWindow
{
    private OutputHistoryComparisonViewModel? _comparisonFindModel;
    private Control? _comparisonFindOrigin;
    private CancellationTokenSource? _comparisonFindRequest;
    private IReadOnlyList<CapturedOutputComparison.ComparedOutputRow>? _comparisonFindRows;
    private string? _comparisonFindQuery;
    private IReadOnlyList<OutputComparisonSearch.Hit> _comparisonFindHits = [];
    private int _comparisonFindPosition = -1;
    private long _comparisonRevealRevision;

    private void ConfigureComparisonFind()
    {
        CompareFindInput.TextChanged += (_, _) => RefreshComparisonFind();
        DataContextChanged += (_, _) => BindComparisonFind(DataContext as OutputHistoryComparisonViewModel);
        Closed += (_, _) => BindComparisonFind(null);
    }

    private void BindComparisonFind(OutputHistoryComparisonViewModel? model)
    {
        if (_comparisonFindModel is not null) _comparisonFindModel.PropertyChanged -= OnComparisonFindModelChanged;
        _comparisonFindModel = model;
        CloseComparisonFind(restoreFocus: false);
        if (model is not null) model.PropertyChanged += OnComparisonFindModelChanged;
    }

    private void OnComparisonFindModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OutputHistoryComparisonViewModel.Rows)) RefreshComparisonFind();
    }

    private bool HandleComparisonFindKey(KeyEventArgs e)
    {
        if (e is { Key: Key.F, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta }) return e.Handled = OpenComparisonFind();
        if (!CompareFindBar.IsVisible) return false;
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            CloseComparisonFind(restoreFocus: true);
            return e.Handled = true;
        }
        if ((e.Key == Key.F3 || e.Key == Key.Enter && CompareFindInput.IsFocused) &&
            e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            MoveComparisonFind(forward: e.KeyModifiers == KeyModifiers.None);
            return e.Handled = true;
        }
        if (CompareFindInput.IsFocused && e is { Key: Key.Down, KeyModifiers: KeyModifiers.None } &&
            _comparisonFindPosition >= 0)
            return e.Handled = (CompareFields.SelectedItem is null ? CompareRows : CompareFields).Focus(NavigationMethod.Directional);
        return false;
    }

    private void OnOpenCompareFindClick(object? sender, RoutedEventArgs e) => OpenComparisonFind();
    private void OnCompareFindPreviousClick(object? sender, RoutedEventArgs e) => MoveComparisonFind(forward: false);
    private void OnCompareFindNextClick(object? sender, RoutedEventArgs e) => MoveComparisonFind(forward: true);
    private void OnCompareFindCloseClick(object? sender, RoutedEventArgs e) => CloseComparisonFind(restoreFocus: true);

    private bool OpenComparisonFind()
    {
        if (!IsVisible || !CompareFindBar.IsVisible && _comparisonFindModel is not { CanSearch: true }) return false;
        if (!CompareFindBar.IsVisible)
        {
            _comparisonFindOrigin = FocusManager?.GetFocusedElement() as Control;
            CompareFindBar.IsVisible = true;
            RefreshComparisonFind();
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || !CompareFindBar.IsVisible) return;
            CompareFindInput.Focus(NavigationMethod.Tab);
            CompareFindInput.SelectAll();
        }, DispatcherPriority.Loaded);
        return true;
    }

    private void CloseComparisonFind(bool restoreFocus)
    {
        var origin = _comparisonFindOrigin;
        _comparisonFindOrigin = null;
        CompareFindBar.IsVisible = false;
        RefreshComparisonFind();
        if (restoreFocus && (origin is not { IsEffectivelyVisible: true } || !origin.Focus(NavigationMethod.Tab)))
            CompareRows.Focus(NavigationMethod.Tab);
    }

    private void RefreshComparisonFind()
    {
        _comparisonFindRequest?.Cancel();
        _comparisonFindRequest = null;
        _comparisonFindRows = null;
        _comparisonFindQuery = null;
        _comparisonFindHits = [];
        _comparisonFindPosition = -1;
        ++_comparisonRevealRevision;
        UpdateComparisonFindStatus("");
        if (!CompareFindBar.IsVisible || CompareFindInput.Text?.Trim() is not { Length: > 0 } query ||
            _comparisonFindModel is not { } model) return;
        if (!model.CanSearch)
        {
            UpdateComparisonFindStatus("Waiting...");
            return;
        }

        var rows = model.Rows;
        var includeSame = model.IncludeSameFields;
        var request = _comparisonFindRequest = new CancellationTokenSource();
        UpdateComparisonFindStatus("Finding...");
        _ = SearchAsync();

        async Task SearchAsync()
        {
            using (request)
            {
                var token = request.Token;
                try
                {
                    await Task.Delay(100, token);
                    var hits = await Task.Run(() => OutputComparisonSearch.Find(rows, query, includeSame, token), token);
                    if (!ReferenceEquals(request, _comparisonFindRequest) || !ReferenceEquals(model, _comparisonFindModel) ||
                        !ReferenceEquals(rows, model.Rows) || CompareFindInput.Text?.Trim() != query ||
                        !CompareFindBar.IsVisible || !IsVisible) return;
                    _comparisonFindRows = rows;
                    _comparisonFindQuery = query;
                    _comparisonFindHits = hits;
                    UpdateComparisonFindStatus(hits.Count switch { 0 => "No matches", 1 => "1 match", _ => $"{hits.Count:N0} matches" });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                finally { if (ReferenceEquals(request, _comparisonFindRequest)) _comparisonFindRequest = null; }
            }
        }
    }

    private void MoveComparisonFind(bool forward)
    {
        if (!CompareFindBar.IsVisible || _comparisonFindModel is not { CanSearch: true } model ||
            _comparisonFindRows is not { } rows || !ReferenceEquals(rows, model.Rows) || _comparisonFindHits.Count == 0 ||
            CompareFindInput.Text?.Trim() != _comparisonFindQuery) return;

        var count = _comparisonFindHits.Count;
        var position = _comparisonFindPosition < 0 ? (forward ? 0 : count - 1) :
            (_comparisonFindPosition + (forward ? 1 : count - 1)) % count;
        var hit = _comparisonFindHits[position];
        if ((uint)hit.RowIndex >= (uint)rows.Count || !ReferenceEquals(rows[hit.RowIndex], hit.Row)) return;
        var revision = ++_comparisonRevealRevision;
        CompareRows.SelectedIndex = hit.RowIndex;
        if (!ReferenceEquals(model.SelectedRow, hit.Row)) return;
        CompareRows.ScrollIntoView(hit.Row, column: null);
        _comparisonFindPosition = position;
        UpdateComparisonFindStatus($"{position + 1:N0} / {count:N0}");
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || revision != _comparisonRevealRevision || !ReferenceEquals(model, _comparisonFindModel) ||
                !ReferenceEquals(model.Rows, rows) || !ReferenceEquals(model.SelectedRow, hit.Row) ||
                CompareFindInput.Text?.Trim() != _comparisonFindQuery) return;
            if (hit.Field is null)
            {
                CompareFields.SelectedIndex = -1;
                return;
            }
            var fields = model.SelectedFields;
            if ((uint)hit.FieldIndex >= (uint)fields.Count || !ReferenceEquals(fields[hit.FieldIndex], hit.Field)) return;
            CompareFields.SelectedIndex = hit.FieldIndex;
            if (ReferenceEquals(CompareFields.SelectedItem, hit.Field)) CompareFields.ScrollIntoView(hit.Field, column: null);
        }, DispatcherPriority.Loaded);
    }

    private void UpdateComparisonFindStatus(string status)
    {
        CompareFindStatus.Text = status;
        CompareFindPrevious.IsEnabled = CompareFindNext.IsEnabled = _comparisonFindHits.Count > 0;
    }
}
