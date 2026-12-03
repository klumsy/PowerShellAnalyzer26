using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class StopRunspacesWindow : Window
{
    public StopRunspacesWindow() : this([]) { }

    internal StopRunspacesWindow(IReadOnlyList<ReviewedRunspace> review)
    {
        InitializeComponent();
        StopReviewHeading.Text = $"Stop {review.Count} {(review.Count == 1 ? "execution" : "executions")}?";
        ReviewedRunspaceList.ItemsSource = review;
        ConfirmRunspaceStops.IsEnabled = review.Count > 0;
        Opened += (_, _) => CancelRunspaceStops.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
    private void OnStopClick(object? sender, RoutedEventArgs e) => Close(true);
}
