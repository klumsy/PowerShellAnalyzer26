using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private async void OnSaveHtmlClick(object? sender, RoutedEventArgs e) => await TransferHtmlAsync(save: true);
    private async void OnCopyHtmlSourceClick(object? sender, RoutedEventArgs e) => await TransferHtmlAsync(save: false);

    private Task TransferHtmlAsync(bool save) =>
        this.FindAncestorOfType<MainWindow>()?.TransferActiveHtmlAsync(save) ?? Task.CompletedTask;

    private void OnCloseResultsHtmlClick(object? sender, RoutedEventArgs e) => _viewModel?.SelectedRunspace?.CloseResultsHtml();
}
