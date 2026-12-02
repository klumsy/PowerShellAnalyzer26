using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private DocumentDiskMergeWindow? _documentMergeWindow;

    private async void OnMergeDiskChangesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedDocument: { } document }) await ShowDiskMergeAsync(document);
    }

    private async Task ShowDiskMergeAsync(DocumentTabViewModel document)
    {
        if (DataContext is not MainWindowViewModel owner || !IsVisible || _isWorkspacePickerOpen ||
            _documentDiskComparisonWindow is not null) return;
        if (_documentMergeWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        using var merge = owner.CaptureDiskMerge(document, (editor, baseline, disk, composition) =>
            ReferenceEquals(DataContext, owner) && DocumentArea.GetActiveEditorView()?.ApplyDiskMerge(document, editor, baseline, disk, composition) == true);
        if (merge is null) return;

        var origin = FocusManager?.GetFocusedElement();
        var window = _documentMergeWindow = new DocumentDiskMergeWindow { DataContext = merge };
        var applied = await window.ShowDialog<bool>(this);
        if (!ReferenceEquals(_documentMergeWindow, window)) return;
        _documentMergeWindow = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (_documentMergeWindow is null && IsVisible && ReferenceEquals(DataContext, owner) &&
                (applied || origin is not Control { IsEffectivelyVisible: true } control || GetTopLevel(control) != this || !control.Focus()))
                DocumentArea.FocusActiveEditor();
        }, DispatcherPriority.Loaded);
    }

    private void CloseDiskMerge()
    {
        var window = _documentMergeWindow;
        _documentMergeWindow = null;
        window?.Close();
    }
}
