using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal SourcePublicationRequest? CapturePublishSource(DocumentTabViewModel document)
    {
        var draft = new SourcePublicationRequest(document.Title, document.Text, document.IsDirty);
        if (Editor.SelectionLength == 0) return draft;
        if (!ReferenceEquals(DataContext, document) || Editor.Text != document.Text ||
            Editor.TextArea.Selection is RectangleSelection) return null;
        return draft with { Start = Editor.SelectionStart, Length = Editor.SelectionLength };
    }
}
