using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal bool CanRunSelection(MainWindowViewModel owner) =>
        DataContext is DocumentTabViewModel document && owner.CanRunInlineSource(document) &&
        Editor.TextArea.Selection is not RectangleSelection && !string.IsNullOrWhiteSpace(Editor.SelectedText);

    internal Task RunSelectionAsync(MainWindowViewModel owner)
    {
        if (DataContext is not DocumentTabViewModel document || !owner.CanRunInlineSource(document))
            return Task.CompletedTask;
        if (!CanRunSelection(owner))
        {
            owner.StatusText = "Select a contiguous block of PowerShell text to run.";
            return Task.CompletedTask;
        }

        var start = Editor.SelectionStart;
        var length = Editor.SelectionLength;
        var firstLine = Editor.Document.GetLineByOffset(start).LineNumber;
        var lastLine = Editor.Document.GetLineByOffset(start + length - 1).LineNumber;
        return owner.RunSelectedTextAsync(document, Editor.Text, start, length, firstLine, lastLine);
    }
}
