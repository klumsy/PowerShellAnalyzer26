using Avalonia;
using Avalonia.Input;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private VisualLine? _diagnosticHoverLine;

    private bool TryShowDiagnosticHover(PointerEventArgs e)
    {
        var textView = Editor.TextArea.TextView;
        var pointer = e.GetCurrentPoint(textView);
        if (HasEditorAssistanceOverlay || pointer.Properties.IsLeftButtonPressed ||
            pointer.Properties.IsRightButtonPressed || pointer.Properties.IsMiddleButtonPressed ||
            DataContext is not DocumentTabViewModel { HasParseIssues: true } document ||
            Editor.Document is not { } text || Editor.Text != document.Text || !textView.VisualLinesValid ||
            !new Rect(textView.Bounds.Size).Contains(pointer.Position) ||
            textView.GetPositionFloor(pointer.Position + textView.ScrollOffset) is not { } position ||
            textView.GetVisualLine(position.Line) is not { } visualLine)
        {
            return false;
        }

        var line = text.GetLineByNumber(position.Line);
        var offset = text.GetOffset(position.Location);
        foreach (var issue in document.ParseIssues)
        {
            // A text hit alone can clamp to the preceding character in virtual space.
            if (GetDiagnosticSpan(line, issue) is { } span && offset >= span.Offset && offset < span.EndOffset &&
                BackgroundGeometryBuilder.GetRectsForSegment(textView, span).Any(rect => rect.Contains(pointer.Position)))
            {
                _diagnosticHoverLine = visualLine;
                ShowEditorHoverTip("EditorDiagnosticTipText", issue.DisplayText);
                return true;
            }
        }

        return false;
    }

    private static SimpleSegment? GetDiagnosticSpan(DocumentLine line, ParseIssueViewModel issue)
    {
        var start = Math.Max(line.Offset, issue.StartOffset);
        var end = Math.Min(line.EndOffset, issue.EndOffset);
        if (issue.StartOffset == issue.EndOffset && issue.Line == line.LineNumber && line.Length > 0)
        {
            // A point at end of line uses the preceding painted character.
            start = Math.Clamp(start, line.Offset, line.EndOffset - 1);
            end = start + 1;
        }

        return end > start ? new SimpleSegment(start, end - start) : null;
    }
}
