using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private ExternalFileChangesWindow? _externalFileChangesWindow;

    internal async Task ReviewOpenDocumentDiskStateAsync(DocumentTabViewModel document)
    {
        if (DataContext is not MainWindowViewModel owner || !ReferenceEquals(owner.SelectedDocument, document) || !IsVisible)
            return;
        if (document.DiskState == OpenDocumentDiskState.Changed)
            await ShowDiskComparisonAsync(document);
        else if (document.DiskState == OpenDocumentDiskState.Missing)
            await SaveSelectedDocumentAsAsync();
    }

    private async void OnExternalFileChangesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel owner || !IsVisible || _isWorkspacePickerOpen)
            return;
        if (_externalFileChangesWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        var dialog = _externalFileChangesWindow = new ExternalFileChangesWindow(owner);
        var selected = await dialog.ShowDialog<DocumentTabViewModel?>(this);
        if (!ReferenceEquals(_externalFileChangesWindow, dialog)) return;
        _externalFileChangesWindow = null;
        if (selected is null || !ReferenceEquals(DataContext, owner) || !owner.Documents.Contains(selected)) return;
        selected.KeepOpen();
        owner.SelectedDocument = selected;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(DataContext, owner) && ReferenceEquals(owner.SelectedDocument, selected))
                DocumentArea.FocusActiveEditor();
        }, DispatcherPriority.Loaded);
    }

    private void CloseExternalFileChanges()
    {
        var window = _externalFileChangesWindow;
        _externalFileChangesWindow = null;
        window?.Close();
    }
}
