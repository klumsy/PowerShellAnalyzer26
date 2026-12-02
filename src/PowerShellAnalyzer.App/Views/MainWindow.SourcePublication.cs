using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private readonly SourcePublicationFiles _sourcePublicationFiles = new();
    private SourcePublicationWindow? _sourcePublicationWindow;

    private async void OnPublishSourceClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel { SelectedDocument: { } document } owner) return;
        if (_sourcePublicationWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var request = DocumentArea.GetActiveEditorView() is { } editor
            ? editor.CapturePublishSource(document) : new SourcePublicationRequest(document.Title, document.Text, document.IsDirty);
        if (request is null)
        {
            owner.StatusText = "Publish Source needs a contiguous selection. Clear the selection to publish the whole draft.";
            return;
        }
        var window = new SourcePublicationWindow();
        window.Initialize(request, _workspacePicker, _sourcePublicationFiles);
        _sourcePublicationWindow = window;
        try { await window.ShowDialog(this); }
        finally { if (ReferenceEquals(_sourcePublicationWindow, window)) _sourcePublicationWindow = null; }
    }

    private void CloseSourcePublication()
    {
        if (_sourcePublicationWindow is { IsVisible: true } window) window.Close();
        _sourcePublicationWindow = null;
    }
}
