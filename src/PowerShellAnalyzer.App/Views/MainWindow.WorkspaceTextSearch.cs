using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private WorkspaceTextSearchWindow? _workspaceTextSearchWindow;

    private async void OnFindInFilesClick(object? sender, RoutedEventArgs e) => await ShowWorkspaceTextSearchAsync();

    internal Task ShowExplorerFolderTextSearchAsync(FileExplorerItemViewModel folder, TreeViewItem row) =>
        ShowWorkspaceTextSearchAsync(folder, row);

    private async Task ShowWorkspaceTextSearchAsync(FileExplorerItemViewModel? folder = null, TreeViewItem? row = null)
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

        var origin = row ?? FocusManager?.GetFocusedElement();
        var originRetired = false;
        if (!IsOriginCurrent() || viewModel.CreateWorkspaceTextSearch(folder, IsOriginCurrent) is not { } search)
        {
            return;
        }
        var window = new WorkspaceTextSearchWindow { DataContext = search };
        _workspaceTextSearchWindow = window;
        if (row is not null)
        {
            row.DetachedFromVisualTree += RetireOrigin;
            row.DataContextChanged += OnOriginDataContextChanged;
        }

        WorkspaceTextSearchExit? result;
        try
        {
            result = await window.ShowDialog<WorkspaceTextSearchExit?>(this);
        }
        finally
        {
            if (row is not null)
            {
                row.DetachedFromVisualTree -= RetireOrigin;
                row.DataContextChanged -= OnOriginDataContextChanged;
            }
        }
        if (!ReferenceEquals(_workspaceTextSearchWindow, window))
        {
            return;
        }

        _workspaceTextSearchWindow = null;
        if (result is WorkspaceReplaceSeed seed && IsVisible && ReferenceEquals(DataContext, viewModel) && search.IsCurrent)
        {
            await ShowWorkspaceReplacementAsync(seed: seed);
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_workspaceTextSearchWindow is not null || !IsVisible || !ReferenceEquals(DataContext, viewModel) || !search.IsCurrent)
            {
                return;
            }

            if (result is WorkspaceTextSearchActivation { Match: var match, Document: var document } activation)
            {
                if (ReferenceEquals(viewModel.SelectedDocument, document) && document.SourcePath == activation.SourcePath &&
                    match.LocateIn(document.Text) is { } offset)
                {
                    DocumentArea.FocusActiveSearchMatch(document, offset, match.MatchedText.Length);
                }
            }
            else if (origin is not Control { IsEffectivelyVisible: true } control || GetTopLevel(control) != this || !control.Focus())
            {
                DocumentArea.FocusActiveEditor();
            }
        }, DispatcherPriority.Loaded);

        bool IsOriginCurrent() => row is null || !originRetired && row.IsEffectivelyVisible &&
            ReferenceEquals(row.DataContext, folder) && GetTopLevel(row) == this;

        void OnOriginDataContextChanged(object? sender, EventArgs e)
        {
            if (!ReferenceEquals(row!.DataContext, folder)) RetireOrigin(sender, e);
        }

        void RetireOrigin(object? sender, EventArgs e)
        {
            originRetired = true;
            // Invalidate now, but close the modal outside the tree's collection/layout callback.
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_workspaceTextSearchWindow, window)) CloseWorkspaceTextSearch();
            });
        }
    }

    private void CloseWorkspaceTextSearch()
    {
        var window = _workspaceTextSearchWindow;
        _workspaceTextSearchWindow = null;
        window?.Close();
    }
}
