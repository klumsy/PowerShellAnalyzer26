using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkspaceTextSearchWindow? _workspaceTextSearchWindow;

    private async void OnFindInFilesClick(object? sender, RoutedEventArgs e) => await ShowWorkspaceTextSearchAsync();

    private async Task ShowWorkspaceTextSearchAsync()
    {
        if (DataContext is not MainWindowViewModel viewModel || !IsVisible || _isWorkspacePickerOpen)
        {
            return;
        }

        if (!viewModel.CanOpenWorkspaceQuickOpen)
        {
            viewModel.StatusText = "Open a workspace folder to use Find in Files.";
            return;
        }

        if (_workspaceTextSearchWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var origin = FocusManager?.GetFocusedElement();
        var search = viewModel.CreateWorkspaceTextSearch();
        var window = new WorkspaceTextSearchWindow { DataContext = search };
        _workspaceTextSearchWindow = window;
        var match = await window.ShowDialog<WorkspaceTextMatch?>(this);
        if (!ReferenceEquals(_workspaceTextSearchWindow, window))
        {
            return;
        }

        _workspaceTextSearchWindow = null;
        var document = viewModel.SelectedDocument;
        Dispatcher.UIThread.Post(() =>
        {
            if (_workspaceTextSearchWindow is not null || !IsVisible || !ReferenceEquals(DataContext, viewModel) || !search.IsCurrent)
            {
                return;
            }

            if (match is not null)
            {
                if (document is not null && ReferenceEquals(viewModel.SelectedDocument, document) && match.LocateIn(document.Text) is { } offset)
                {
                    DocumentArea.FocusActiveSearchMatch(document, offset, match.MatchedText.Length);
                }
            }
            else if (origin is not Control { IsEffectivelyVisible: true } control || GetTopLevel(control) != this || !control.Focus())
            {
                DocumentArea.FocusActiveEditor();
            }
        }, DispatcherPriority.Loaded);
    }

    private void CloseWorkspaceTextSearch()
    {
        var window = _workspaceTextSearchWindow;
        _workspaceTextSearchWindow = null;
        window?.Close();
    }
}
