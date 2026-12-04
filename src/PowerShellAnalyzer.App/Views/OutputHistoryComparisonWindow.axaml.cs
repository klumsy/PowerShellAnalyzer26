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
    private bool _showingField;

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
        if (_showingField || !IsVisible || DataContext is not OutputHistoryComparisonViewModel { SelectedRow: { } row } model ||
            !model.SelectedFields.Any(candidate => ReferenceEquals(candidate, field))) return;
        _showingField = true;
        try { await new ComparedFieldValuesWindow(row.Identity, field).ShowDialog(this); }
        finally
        {
            _showingField = false;
            if (IsVisible && ReferenceEquals(DataContext, model) && ReferenceEquals(model.SelectedRow, row) &&
                ReferenceEquals(CompareFields.SelectedItem, field))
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
        window.Show(owner);
    }
}
