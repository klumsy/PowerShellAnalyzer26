using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private bool _savingResultsHtml;

    private async void OnSaveResultsHtmlClick(object? sender, RoutedEventArgs e)
    {
        if (_savingResultsHtml || this.FindAncestorOfType<MainWindow>() is not { } window) return;
        _savingResultsHtml = true;
        try { await window.SaveActiveResultsHtmlAsync(); }
        finally { _savingResultsHtml = false; }
    }

    private void OnCloseResultsHtmlClick(object? sender, RoutedEventArgs e) => _viewModel?.SelectedRunspace?.CloseResultsHtml();
}
