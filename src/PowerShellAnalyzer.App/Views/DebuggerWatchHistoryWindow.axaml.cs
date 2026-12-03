using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerWatchHistoryWindow : Window
{
    public DebuggerWatchHistoryWindow()
    {
        InitializeComponent();
        Opened += (_, _) => WatchHistoryGrid.Focus(NavigationMethod.Tab);
    }

    internal DebuggerWatchHistoryWindow(DebuggerWatchHistorySnapshot snapshot) : this()
    {
        WatchHistoryExpression.Text = snapshot.Expression;
        ToolTip.SetTip(WatchHistoryExpression, snapshot.Expression);
        WatchHistoryCoverage.Text = $"{snapshot.Rows.Count} captured  |  Latest value per stop and frame. Reviewing does not evaluate the watch.";
        WatchHistoryGrid.ItemsSource = snapshot.Rows;
        WatchHistoryGrid.SelectedIndex = 0;
    }

    private DebuggerWatchHistoryRow? Selected => WatchHistoryGrid.SelectedItem as DebuggerWatchHistoryRow;

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        HistorySelectedLabel.Text = Selected?.DetailLabel;
        ToolTip.SetTip(HistorySelectedLabel, Selected?.DetailLabel);
        HistorySelectedValue.Text = Selected?.Value;
        HistorySetBaseline.IsEnabled = HistoryCopyValue.IsEnabled = Selected is not null;
    }

    private void OnSetBaselineClick(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        HistoryBaselinePanel.IsVisible = HistoryClearBaseline.IsVisible = true;
        HistoryDetails.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        HistoryDetails.ColumnSpacing = 8;
        HistoryBaselineLabel.Text = row.DetailLabel;
        ToolTip.SetTip(HistoryBaselineLabel, row.DetailLabel);
        HistoryBaselineValue.Text = row.Value;
        WatchHistoryGrid.Focus(NavigationMethod.Tab);
    }

    private void OnClearBaselineClick(object? sender, RoutedEventArgs e)
    {
        HistoryBaselinePanel.IsVisible = HistoryClearBaseline.IsVisible = false;
        HistoryDetails.ColumnDefinitions[0].Width = new GridLength(0);
        HistoryDetails.ColumnSpacing = 0;
        HistoryBaselineLabel.Text = HistoryBaselineValue.Text = null;
        WatchHistoryGrid.Focus(NavigationMethod.Tab);
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } row || Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(row.Value);
        await clipboard.FlushAsync();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
