using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultGroupOrderWindow : Window
{
    public ResultGroupOrderWindow()
    {
        InitializeComponent();
        Opened += (_, _) => GroupOrderMode.Focus(NavigationMethod.Tab);
    }

    internal ResultGroupOrderWindow(ResultGroupOrder? current, IReadOnlyList<ResultSummaryColumn> measures) : this()
    {
        GroupOrderMeasure.ItemsSource = measures;
        GroupOrderMode.SelectedIndex = current is null ? 0 : (int)current.Kind + 1;
        GroupOrderMeasure.SelectedItem = measures.FirstOrDefault(item => item.Key == current?.Column) ?? measures.FirstOrDefault();
        GroupOrderDirection.SelectedIndex = current is { Descending: false } ? 1 : 0;
        UpdateChoices();
    }

    internal ResultGroupOrder? Order { get; private set; }

    private void OnOrderChanged(object? sender, SelectionChangedEventArgs e) => UpdateChoices();

    private void UpdateChoices()
    {
        if (GroupOrderCoverage is null) return;
        var numeric = GroupOrderMode.SelectedIndex >= 2;
        GroupOrderMeasureLabel.IsVisible = GroupOrderMeasure.IsVisible = numeric;
        GroupOrderDirectionLabel.IsVisible = GroupOrderDirection.IsVisible = GroupOrderMode.SelectedIndex > 0;
        ApplyGroupOrder.IsEnabled = GroupOrderMode.SelectedIndex >= 0 && (!numeric || GroupOrderMeasure.SelectedItem is ResultSummaryColumn);
        GroupOrderCoverage.Text = numeric
            ? GroupOrderMeasure.ItemCount == 0 ? "No captured numeric columns in this output. Choose row count or group key."
                : "Missing, text, and non-finite values are excluded. Groups with no number come last."
            : "Ties follow the current group key order.";
    }

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        if (!ApplyGroupOrder.IsEnabled) return;
        var mode = GroupOrderMode.SelectedIndex;
        Order = mode == 0 ? null : new((ResultGroupOrderKind)(mode - 1), GroupOrderDirection.SelectedIndex == 0,
            mode >= 2 ? (GroupOrderMeasure.SelectedItem as ResultSummaryColumn)?.Key : null);
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
