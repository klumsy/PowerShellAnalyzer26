using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private SnippetLibraryWindow? _snippetLibraryWindow;

    private async void OnSnippetLibraryClick(object? sender, RoutedEventArgs e) => await ShowSnippetLibraryAsync(fromSelection: false);
    private async void OnSaveSelectionAsSnippetClick(object? sender, RoutedEventArgs e) => await ShowSnippetLibraryAsync(fromSelection: true);

    private async Task ShowSnippetLibraryAsync(bool fromSelection)
    {
        if (_snippetLibraryWindow is not null || !IsVisible || DataContext is not MainWindowViewModel { SelectedDocument: not null } model) return;
        var target = DocumentArea.GetSnippetEditorTarget();
        if (fromSelection && target?.Selection is not { Length: > 0 and <= 16384 })
        {
            model.StatusText = "Select up to 16,384 characters in the editor to save a snippet.";
            return;
        }

        var dialog = new SnippetLibraryWindow
        {
            DataContext = model.CreateSnippetLibrary(fromSelection ? target?.Selection : null),
            ChoosePath = (owner, export) => _workspacePicker.PickSnippetExchangePathAsync(owner, export)
        };
        _snippetLibraryWindow = dialog;
        try
        {
            var chosen = await ShowKeyboardDialogAsync<SnippetDefinition?>(dialog);
            if (chosen is null || !IsVisible || !ReferenceEquals(DataContext, model)) return;
            if (target is not null && Equals(target, DocumentArea.GetSnippetEditorTarget()))
                DocumentArea.InsertSnippetIntoActiveEditor(chosen);
            else
                model.StatusText = "The editor changed; the snippet was not inserted.";
        }
        finally { _snippetLibraryWindow = null; }
    }
}
