using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class OutputHistoryComparisonWindow : Window
{
    private bool _showingDetail;

    public OutputHistoryComparisonWindow()
    {
        InitializeComponent();
        ConfigureComparisonFind();
        Opened += (_, _) =>
        {
            CompareCurrentPicker.Focus();
            (DataContext as OutputHistoryComparisonViewModel)?.Refresh();
        };
        AddHandler(KeyDownEvent, async (_, args) =>
        {
            if (CompareBaselinePicker.IsDropDownOpen || CompareCurrentPicker.IsDropDownOpen ||
                CompareMatchPicker.IsDropDownOpen || CompareStateFilter.IsDropDownOpen || HandleComparisonFindKey(args)) return;
            if (args is { Key: Key.Left or Key.Right, KeyModifiers: KeyModifiers.Alt } && CompareRows.IsKeyboardFocusWithin)
            {
                args.Handled = true;
                await InspectRowAsync(args.Key == Key.Left, CompareRows);
                return;
            }
            if (args is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } && CompareFields.IsKeyboardFocusWithin &&
                CompareFields.SelectedItem is CapturedOutputComparison.ComparedOutputField field)
            {
                args.Handled = true;
                await ShowFieldAsync(field, CompareFields);
                return;
            }
            if (args is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } && CompareRows.IsKeyboardFocusWithin &&
                DataContext is OutputHistoryComparisonViewModel { SelectedFields.Count: > 0 })
            {
                if (CompareFields.SelectedIndex < 0) CompareFields.SelectedIndex = 0;
                args.Handled = CompareFields.Focus(NavigationMethod.Directional);
                return;
            }
            if (args is not { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
                return;
            args.Handled = true;
            Close();
        }, RoutingStrategies.Tunnel);
    }

    private void OnCompareFieldSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        CompareViewFieldValues.IsEnabled = CompareFields.SelectedItem is CapturedOutputComparison.ComparedOutputField;

    private async void OnCompareFieldDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && (control as DataGridRow ?? control.FindAncestorOfType<DataGridRow>())?.DataContext
            is CapturedOutputComparison.ComparedOutputField field)
            await ShowFieldAsync(field, CompareFields);
    }

    private async void OnViewFieldValuesClick(object? sender, RoutedEventArgs e)
    {
        if (CompareFields.SelectedItem is CapturedOutputComparison.ComparedOutputField field)
            await ShowFieldAsync(field, CompareViewFieldValues);
    }

    private async Task ShowFieldAsync(CapturedOutputComparison.ComparedOutputField field, Control returnFocus)
    {
        if (_showingDetail || !IsVisible || DataContext is not OutputHistoryComparisonViewModel { SelectedRow: { } row } model ||
            !model.SelectedFields.Any(candidate => ReferenceEquals(candidate, field))) return;
        _showingDetail = true;
        try
        {
            await KeyboardDialog.ShowAsync<object?>(this, new ComparedFieldValuesWindow(row.Identity, field,
                model.GetSnapshotFieldInspection(baseline: true, field), model.GetSnapshotFieldInspection(baseline: false, field)));
        }
        finally
        {
            _showingDetail = false;
            if (IsVisible && ReferenceEquals(DataContext, model) && ReferenceEquals(model.SelectedRow, row) &&
                ReferenceEquals(CompareFields.SelectedItem, field))
                returnFocus.Focus();
        }
    }

    private async void OnInspectBaselineClick(object? sender, RoutedEventArgs e) => await InspectRowAsync(true, CompareInspectBaseline);
    private async void OnInspectCurrentClick(object? sender, RoutedEventArgs e) => await InspectRowAsync(false, CompareInspectCurrent);

    private async Task InspectRowAsync(bool baseline, Control returnFocus)
    {
        if (_showingDetail || !IsVisible || DataContext is not OutputHistoryComparisonViewModel { SelectedRow: { } row } model)
            return;
        var dialog = model.GetRowInspection(baseline) switch
        {
            OutputHistoryComparisonViewModel.SnapshotInspection snapshot => (Window)new ResultsSnapshotWindow(snapshot),
            OutputHistoryComparisonViewModel.HistoryRowInspection history =>
                new OutputHistoryWindow(history.Label, history.History, history.Output),
            _ => null
        };
        if (dialog is null) return;
        _showingDetail = true;
        try { await KeyboardDialog.ShowAsync<object?>(this, dialog); }
        finally
        {
            _showingDetail = false;
            if (IsVisible && ReferenceEquals(DataContext, model) && ReferenceEquals(model.SelectedRow, row))
                returnFocus.Focus();
        }
    }

    private void OnSwapClick(object? sender, RoutedEventArgs e) => (DataContext as OutputHistoryComparisonViewModel)?.Swap();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    internal static void ShowLiveComparison(Window owner, string baselineFile, ResultSnapshot baseline,
        LiveResultsComparisonCapture current)
    {
        var comparison = new OutputHistoryComparisonViewModel(baselineFile, baseline, current);
        var window = new OutputHistoryComparisonWindow { DataContext = comparison };
        window.Closed += (_, _) => comparison.Dispose();
        KeyboardDialog.Show(owner, window);
    }
}
