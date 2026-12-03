using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkspaceReplaceWindow : Window
{
    public WorkspaceReplaceWindow()
    {
        InitializeComponent();
        Opened += (_, _) => (Model?.IsRename == true ? RenameSymbolInput :
            Model?.Query.Length > 0 ? ReplaceNewTextInput : ReplaceSearchInput).Focus();
        Closed += (_, _) => Model?.Dispose();
    }

    private WorkspaceReplaceViewModel? Model => DataContext as WorkspaceReplaceViewModel;
    private async void OnReview(object? sender, RoutedEventArgs e) { if (Model is { } model) await model.ReviewAsync(); }
    private async void OnApply(object? sender, RoutedEventArgs e)
    {
        if (Model is { } model && await model.ApplyAsync() && IsVisible) Close(true);
    }
    private void OnIncludeAll(object? sender, RoutedEventArgs e) => Model?.SetAllIncluded(true);
    private void OnExcludeAll(object? sender, RoutedEventArgs e) => Model?.SetAllIncluded(false);
    private void OnClearFilePatterns(object? sender, RoutedEventArgs e)
    {
        ReplaceFilesInput.Focus(NavigationMethod.Tab);
        ReplaceFilesInput.Clear();
    }
    private void OnClose(object? sender, RoutedEventArgs e) => Close(false);
}
