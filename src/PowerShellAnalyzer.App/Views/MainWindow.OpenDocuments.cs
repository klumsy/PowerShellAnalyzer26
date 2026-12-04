using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private OpenDocumentsWindow? _openDocumentsWindow;

    private async void OnOpenDocumentsClick(object? sender, RoutedEventArgs e) => await ShowOpenDocumentsAsync();

    private async Task ShowOpenDocumentsAsync()
    {
        if (!IsVisible || _isWorkspacePickerOpen || DataContext is not MainWindowViewModel { CanSwitchDocuments: true } owner)
            return;
        if (_openDocumentsWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var before = owner.SelectedDocument;
        var origin = FocusManager?.GetFocusedElement();
        var window = new OpenDocumentsWindow { DataContext = owner.CreateOpenDocumentsPicker() };
        _openDocumentsWindow = window;
        var choice = await window.ShowDialog<OpenDocumentsViewModel.Row?>(this);
        if (!ReferenceEquals(_openDocumentsWindow, window)) return;
        _openDocumentsWindow = null;
        if (!IsVisible || !ReferenceEquals(DataContext, owner) || !ReferenceEquals(owner.SelectedDocument, before)) return;

        var switched = choice is { } row && row.Document.SourcePathRevision == row.PathRevision && owner.TrySwitchDocument(row.Document);
        var expected = owner.SelectedDocument;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || _openDocumentsWindow is not null || !ReferenceEquals(DataContext, owner) ||
                !ReferenceEquals(owner.SelectedDocument, expected)) return;
            if (switched || origin is not Control { IsEffectivelyVisible: true } control || GetTopLevel(control) != this || !control.Focus())
                DocumentArea.FocusActiveEditor();
        }, DispatcherPriority.Loaded);
    }

    private void OnDocumentSwitcherKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _isWorkspacePickerOpen || DataContext is not MainWindowViewModel { CanSwitchDocuments: true } owner)
            return;
        if (e.Key == Key.O && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt))
        {
            e.Handled = true;
            _ = ShowOpenDocumentsAsync();
            return;
        }
        if (e.Key != Key.Tab || e.KeyModifiers != KeyModifiers.Control || owner.MostRecentOtherDocument() is not { } previous ||
            !owner.TrySwitchDocument(previous)) return;
        e.Handled = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && ReferenceEquals(DataContext, owner) && ReferenceEquals(owner.SelectedDocument, previous))
                DocumentArea.FocusActiveEditor();
        }, DispatcherPriority.Loaded);
    }

    private void CloseOpenDocuments()
    {
        var window = _openDocumentsWindow;
        _openDocumentsWindow = null;
        window?.Close();
    }
}
