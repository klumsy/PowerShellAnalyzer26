using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal bool CanCreateRunnableRegion => CanEditLines && Editor.SelectionLength > 0 &&
        (_attachedDocument?.SourcePath is not { } path || Path.GetExtension(path).ToLowerInvariant() is ".ps1" or ".psm1");

    internal RunnableRegionTarget? CaptureRunnableRegion() =>
        CanCreateRunnableRegion && _attachedDocument is { } document && Editor.Text == document.Text
            ? new(document, Editor.Document, Editor.Document.Version, document.TextRevision, document.SourcePathRevision,
                new(Editor.SelectionStart, Editor.SelectionStart + Editor.SelectionLength), Editor.CaretOffset)
            : null;

    internal bool InsertRunnableRegion(RunnableRegionTarget target, RunnableRegionEdit edit)
    {
        if (CaptureRunnableRegion() != target) return false;
        DismissCompletion();
        DismissSignatureHelp();
        DismissDataTip();
        EndEditorSnippet();
        using (target.Buffer.RunUpdate())
        {
            target.Buffer.Insert(edit.End, edit.Closing);
            target.Buffer.Insert(edit.Start, edit.Opening);
        }

        var start = edit.Start + edit.Opening.Length;
        var end = edit.End + edit.Opening.Length;
        var backwards = target.Caret == target.Range.Start;
        RevealOffset(backwards ? start : end);
        Editor.TextArea.Selection = Selection.Create(Editor.TextArea, backwards ? end : start, backwards ? start : end);
        FocusEditor();
        return true;
    }

    internal sealed record RunnableRegionTarget(DocumentTabViewModel Document, TextDocument Buffer, ITextSourceVersion Version,
        long TextRevision, long PathRevision, ScriptSelectionRange Range, int Caret);
}
