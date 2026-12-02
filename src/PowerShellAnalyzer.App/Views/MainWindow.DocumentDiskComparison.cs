using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private DocumentDiskComparisonWindow? _documentDiskComparisonWindow;

    private async void OnCompareWithDiskClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedDocument: { } document })
        {
            await ShowDiskComparisonAsync(document);
        }
    }

    private async Task ShowDiskComparisonAsync(DocumentTabViewModel document)
    {
        if (DataContext is not MainWindowViewModel owner || !IsVisible || _isWorkspacePickerOpen || _documentMergeWindow is not null)
        {
            return;
        }
        if (_documentDiskComparisonWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        using var comparison = owner.CaptureDiskComparison(document);
        if (comparison is null)
        {
            return;
        }
        var origin = FocusManager?.GetFocusedElement();
        var window = _documentDiskComparisonWindow = new DocumentDiskComparisonWindow { DataContext = comparison };
        var merge = await window.ShowDialog<bool>(this);
        if (!ReferenceEquals(_documentDiskComparisonWindow, window))
        {
            return;
        }
        _documentDiskComparisonWindow = null;
        if (merge && ReferenceEquals(DataContext, owner))
        {
            await ShowDiskMergeAsync(document);
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (_documentDiskComparisonWindow is null && IsVisible && ReferenceEquals(DataContext, owner) &&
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
        var window = _documentDiskComparisonWindow;
        _documentDiskComparisonWindow = null;
        window?.Close();
    }
}
