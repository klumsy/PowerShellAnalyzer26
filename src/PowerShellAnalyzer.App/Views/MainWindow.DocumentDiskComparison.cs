using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private DocumentDiskComparisonWindow? _documentComparisonWindow;

    private async void OnCompareWithDiskClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedDocument: { } document })
        {
            await ShowDiskComparisonAsync(document);
        }
    }

    private Task ShowDiskComparisonAsync(DocumentTabViewModel document) =>
        DataContext is MainWindowViewModel owner && owner.CaptureDiskComparison(document) is { } comparison
            ? ShowDocumentComparisonAsync(owner, comparison, () => ShowDiskMergeAsync(document))
            : Task.CompletedTask;

    internal Task ShowExplorerComparisonAsync(FileExplorerItemViewModel baseline, FileExplorerItemViewModel current,
        Func<bool> isSelectionCurrent, Func<bool> restoreFocus) =>
        DataContext is MainWindowViewModel owner && owner.CaptureExplorerComparison(baseline, current, isSelectionCurrent) is { } comparison
            ? ShowDocumentComparisonAsync(owner, comparison, restoreFocus: restoreFocus)
            : Task.CompletedTask;

    internal Task ShowExplorerGitComparisonAsync(FileExplorerItemViewModel item, Func<bool> isSelectionCurrent, Func<bool> restoreFocus) =>
        DataContext is MainWindowViewModel owner && owner.CaptureExplorerGitComparison(item, isSelectionCurrent) is { } comparison
            ? ShowDocumentComparisonAsync(owner, comparison, restoreFocus: restoreFocus)
            : Task.CompletedTask;

    private async Task ShowDocumentComparisonAsync(MainWindowViewModel owner, DocumentComparisonViewModel comparison,
        Func<Task>? openMerge = null, Func<bool>? restoreFocus = null)
    {
        using var snapshot = comparison;
        if (!IsVisible || _isWorkspacePickerOpen || _documentMergeWindow is not null)
        {
            return;
        }
        if (_documentComparisonWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        var origin = FocusManager?.GetFocusedElement();
        var window = _documentComparisonWindow = new DocumentDiskComparisonWindow { DataContext = comparison };
        var merge = await window.ShowDialog<bool>(this);
        if (!ReferenceEquals(_documentComparisonWindow, window))
        {
            return;
        }
        _documentComparisonWindow = null;
        if (merge && openMerge is not null && ReferenceEquals(DataContext, owner))
        {
            await openMerge();
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (_documentComparisonWindow is null && IsVisible && ReferenceEquals(DataContext, owner) && restoreFocus?.Invoke() != true &&
                (origin is not Control { IsEffectivelyVisible: true } control || GetTopLevel(control) != this || !control.Focus()))
            {
                DocumentArea.FocusActiveEditor();
            }
        }, DispatcherPriority.Loaded);
    }

    private void CloseDiskComparison()
    {
        CloseExternalFileChanges();
        CloseDiskMerge();
        var window = _documentComparisonWindow;
        _documentComparisonWindow = null;
        window?.Close();
    }
}
