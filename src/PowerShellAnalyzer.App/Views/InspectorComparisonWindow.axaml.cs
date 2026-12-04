using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorComparisonWindow : Window
{
    private bool _showingField;

    public InspectorComparisonWindow()
    {
        InitializeComponent();
        Opened += (_, _) => (DataContext is InspectorComparisonViewModel { IsResultComparison: true }
            ? (Control)ComparisonFilter : ComparisonShowSame).Focus(NavigationMethod.Tab);
        AddHandler(KeyDownEvent, OnComparisonKeyDown, RoutingStrategies.Tunnel);
    }

    private async void OnComparisonKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && ComparisonGrid.IsKeyboardFocusWithin &&
                 ComparisonGrid.SelectedItem is CapturedPropertyComparison.Row row)
        {
            e.Handled = true;
            await ShowValuesAsync(row, ComparisonGrid);
        }
    }

    private void OnComparisonSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ComparisonViewValues.IsEnabled = ComparisonGrid.SelectedItem is CapturedPropertyComparison.Row;

    private async void OnComparisonDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && (control as DataGridRow ?? control.FindAncestorOfType<DataGridRow>())?.DataContext
            is CapturedPropertyComparison.Row row)
            await ShowValuesAsync(row, ComparisonGrid);
    }

    private async void OnViewValuesClick(object? sender, RoutedEventArgs e)
    {
        if (ComparisonGrid.SelectedItem is CapturedPropertyComparison.Row row)
            await ShowValuesAsync(row, ComparisonViewValues);
    }

    private async Task ShowValuesAsync(CapturedPropertyComparison.Row row, Control returnFocus)
    {
        if (_showingField || !IsVisible || DataContext is not InspectorComparisonViewModel model ||
            !model.VisibleRows.Any(candidate => ReferenceEquals(candidate, row))) return;
        _showingField = true;
        try { await new ComparedFieldValuesWindow($"{model.BaselineLabel} -> {model.CurrentLabel}", row).ShowDialog(this); }
        finally
        {
            _showingField = false;
            if (IsVisible && ReferenceEquals(DataContext, model) && ReferenceEquals(ComparisonGrid.SelectedItem, row))
                returnFocus.Focus();
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
