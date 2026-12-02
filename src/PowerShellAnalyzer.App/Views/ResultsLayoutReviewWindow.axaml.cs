using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultsLayoutReviewWindow : Window
{
    public ResultsLayoutReviewWindow() => InitializeComponent();
    internal ResultsLayoutReviewWindow(ResultsLayoutReview review) : this() => DataContext = review;

    private void OnApply(object? sender, RoutedEventArgs args)
    {
        if (DataContext is ResultsLayoutReview { CanApply: true }) Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs args) => Close(false);
}
