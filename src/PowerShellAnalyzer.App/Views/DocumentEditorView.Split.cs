using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal DocumentEditorSplitView? SplitHost { get; init; }
    internal bool IsSecondaryPane { get; init; }
    internal bool IsSyncingBuffer => _syncingFromViewModel;
    private bool IsActivePane => SplitHost is null || ReferenceEquals(SplitHost.ActiveEditor, this);

    internal void BindSplitBuffer(DocumentEditorView? primary)
    {
        _syncingFromViewModel = true;
        try
        {
            ResetOutline();
            if (_foldingManager is not null)
            {
                FoldingManager.Uninstall(_foldingManager);
                _foldingManager = null;
            }
            Editor.Document = primary?.Editor.Document ?? new TextDocument();
            if (primary is not null) InstallOutlining();
        }
        finally
        {
            _syncingFromViewModel = false;
        }
    }

    internal void AdoptSplitLocation(DocumentEditorView other)
    {
        if (DataContext is not DocumentTabViewModel document || !ReferenceEquals(document, other.DataContext)) return;
        var offset = other.Editor.CaretOffset;
        var start = other.Editor.SelectionStart;
        var length = other.Editor.SelectionLength;
        RevealOffset(offset);
        Editor.Select(start, length);
        Editor.CaretOffset = offset;
        PublishSplitCaret();
    }

    internal void PublishSplitCaret()
    {
        if (DataContext is not DocumentTabViewModel document) return;
        _syncingFromEditor = true;
        try { UpdateDocumentCaretFromEditor(document); }
        finally { _syncingFromEditor = false; }
        UpdateActiveParseIssueFromCaret();
    }
}
