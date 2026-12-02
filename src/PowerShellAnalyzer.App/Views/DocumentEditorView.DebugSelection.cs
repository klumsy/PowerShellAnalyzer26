using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal Task DebugSelectionAsync(MainWindowViewModel owner)
    {
        if (DataContext is not DocumentTabViewModel document) return Task.CompletedTask;
        var selection = Editor.TextArea.Selection;
        var segments = selection.Segments.Take(2).ToArray();
        if (segments is not [var segment] || segment.Length == 0)
        {
            owner.StatusText = "Select a contiguous block of PowerShell statements to debug.";
            return Task.CompletedTask;
        }

        return owner.DebugSelectionAsync(document, segment.StartOffset, segment.Length, () =>
            ReferenceEquals(DataContext, document) && ReferenceEquals(Editor.TextArea.Selection, selection));
    }
}
