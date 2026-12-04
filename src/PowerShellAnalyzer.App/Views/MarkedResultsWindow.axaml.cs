using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MarkedResultsWindow : Window
{
    private const string OrderDetails = "Pipeline order, including filtered-out rows. CSV uses the displayed grouped columns.";
    private const string CompareDetails = "Compare uses the earlier pipeline output as the baseline.";
    private Func<MarkedResultReview?>? _capture;
    private Func<int, bool>? _unmark;
    private Action? _clear;
    private Func<MarkedResultReview, string, string, CancellationToken, Task<InspectorComparisonViewModel?>>? _compare;
    private CancellationTokenSource? _comparisonRequest;
    private InspectorComparisonWindow? _comparisonWindow;
    private MarkedResultReview? _review;

    public MarkedResultsWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            Reload();
            MarkedResultList.Focus();
        };
        Closed += (_, _) =>
        {
            _comparisonRequest?.Cancel();
            if (_comparisonWindow is { IsVisible: true } window) window.Close();
        };
        AddHandler(KeyDownEvent, OnReviewKeyDown, RoutingStrategies.Tunnel);
    }

    internal MarkedResultsWindow(Func<MarkedResultReview?> capture, Func<int, bool> unmark, Action clear,
        Func<MarkedResultReview, string, string, CancellationToken, Task<InspectorComparisonViewModel?>> compare) : this()
    {
        _capture = capture;
        _unmark = unmark;
        _clear = clear;
        _compare = compare;
    }

    private void Reload()
    {
        _comparisonRequest?.Cancel();
        var selection = Math.Max(0, MarkedResultList.SelectedIndex);
        _review = _capture?.Invoke();
        var items = _review?.Rows.Select(MarkedResultListItem.Create).ToArray() ?? [];
        MarkedResultList.ItemsSource = items;
        MarkedResultList.SelectedIndex = items.Length == 0 ? -1 : Math.Min(selection, items.Length - 1);
        MarkedResultsHeading.Text = items.Length == 1 ? "1 marked output" : $"{items.Length:N0} marked outputs";
        StoreMarks.IsEnabled = ClearMarks.IsEnabled = items.Length > 0;
        CompareMarks.IsEnabled = items.Length == 2 && _comparisonRequest is null;
        MarkedResultsDetails.Text = items.Length == 2 ? CompareDetails : OrderDetails;
        ExportMarks.IsEnabled = items.Length > 0 && _review is { Columns.Length: > 0 };
        NoMarkedResultsText.IsVisible = items.Length == 0;
        RemoveMark.IsEnabled = MarkedResultList.SelectedIndex >= 0;
    }

    private void RemoveSelected()
    {
        if (MarkedResultList.SelectedItem is MarkedResultListItem item && _unmark?.Invoke(item.Ordinal - 1) == true) Reload();
    }

    private void OnReviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Delete && MarkedResultList.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            RemoveSelected();
        }
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        RemoveMark.IsEnabled = MarkedResultList.SelectedItem is MarkedResultListItem;

    private void OnRemoveClick(object? sender, RoutedEventArgs e) => RemoveSelected();
    private void OnClearClick(object? sender, RoutedEventArgs e) { _clear?.Invoke(); Reload(); }
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private void OnExportClick(object? sender, RoutedEventArgs e) => Finish(export: true);
    private void OnStoreClick(object? sender, RoutedEventArgs e) => Finish(export: false);

    private async void OnCompareClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || _comparisonRequest is not null || _comparisonWindow is not null ||
            _review is not { Rows: [var before, var after] } review || _compare is null || review.History.IsCancellationRequested)
            return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(review.History.Token);
        _comparisonRequest = request;
        CompareMarks.IsEnabled = false;
        MarkedResultsDetails.Text = "Comparing stored properties...";
        try
        {
            var comparison = await _compare(review, MarkedResultListItem.Describe(before), MarkedResultListItem.Describe(after), request.Token);
            if (request.IsCancellationRequested || !IsVisible || !ReferenceEquals(_review, review)) return;
            if (comparison is null)
            {
                MarkedResultsDetails.Text = "The captured results changed or are no longer available for comparison.";
                return;
            }

            var dialog = new InspectorComparisonWindow { DataContext = comparison };
            _comparisonWindow = dialog;
            var activate = IsActive && dialog.ShowActivated;
            var closed = dialog.ShowDialog(this);
            if (activate && dialog.IsVisible && !dialog.IsActive) dialog.Activate();
            await closed;
            if (IsVisible) MarkedResultsDetails.Text = CompareDetails;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            _comparisonWindow = null;
            _comparisonRequest = null;
            CompareMarks.IsEnabled = _review?.Rows.Length == 2;
        }
    }

    private void Finish(bool export)
    {
        if (_review is { } review) Close(new ReviewAction(review, export));
    }

    internal sealed record ReviewAction(MarkedResultReview Review, bool Export);
}

internal sealed record MarkedResultListItem(int Ordinal, string Caption, string TypeName)
{
    private static readonly string[] PreferredCaptions = ["Name", "Title", "Station", "Id"];

    internal static string Describe(ResultTableRow row)
    {
        var item = Create(row);
        return $"#{item.Ordinal}  {item.Caption}";
    }

    internal static MarkedResultListItem Create(ResultTableRow row)
    {
        var value = PreferredCaptions.Select(column => row[column]).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) ??
            row.Cells.Where(cell => cell.Key != ResultTableColumn.OutputClassKey)
                .Select(cell => cell.Value).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) ?? "(no scalar preview)";
        var end = value.AsSpan().IndexOfAny('\r', '\n');
        if (end >= 0) value = value[..end] + "...";
        if (value.Length > 160) value = value[..157] + "...";
        return new(row.OutputIndex + 1, value, row.OutputClass?.Name ?? row[ResultTableColumn.OutputClassKey]);
    }
}
