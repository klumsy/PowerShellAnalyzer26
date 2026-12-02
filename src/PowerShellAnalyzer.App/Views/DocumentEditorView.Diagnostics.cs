using Avalonia;
using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    internal bool ApplyRuleCorrection(ScriptRuleCorrection correction)
    {
        if (DataContext is not DocumentTabViewModel document || Editor.IsReadOnly ||
            Editor.Document is not { } source || Editor.Text != document.Text ||
            correction.Offset < 0 || correction.Offset > source.TextLength - correction.Before.Length ||
            !string.Equals(source.GetText(correction.Offset, correction.Before.Length), correction.Before, StringComparison.Ordinal))
            return false;

        using (source.RunUpdate())
            source.Replace(correction.Offset, correction.Before.Length, correction.After);
        RevealOffset(correction.Offset);
        Editor.Select(correction.Offset, correction.After.Length);
        FocusEditor();
        return true;
    }

    internal bool NavigateToRuleIssue(ParseIssueViewModel issue)
    {
        if (issue.RuleId is null || DataContext is not DocumentTabViewModel document ||
            Editor.Document is not { } source || Editor.Text != document.Text ||
            issue.StartOffset < 0 || issue.EndOffset <= issue.StartOffset || issue.EndOffset > source.TextLength)
            return false;
        RevealOffset(issue.StartOffset);
        Editor.Select(issue.StartOffset, issue.EndOffset - issue.StartOffset);
        RevealDiagnosticSpan(source, issue.StartOffset, issue);
        FocusEditor();
        return true;
    }

    private VisualLine? _diagnosticHoverLine;

    private void RevealDiagnosticSpan(TextDocument source, int offset, ParseIssueViewModel issue)
    {
        var view = Editor.TextArea.TextView;
        if (Editor.WordWrap || view.Bounds.Width <= 0 || view.Bounds.Height <= 0 ||
            GetDiagnosticSpan(source.GetLineByOffset(offset), issue) is not { } span)
        {
            return;
        }

        view.EnsureVisualLines();
        var start = view.GetVisualPosition(new TextViewPosition(source.GetLocation(span.Offset)), VisualYPosition.TextMiddle);
        var end = view.GetVisualPosition(new TextViewPosition(source.GetLocation(span.EndOffset)), VisualYPosition.TextMiddle);
        // Caret navigation can leave the first character just past the right edge.
        // If the diagnostic is wider than the viewport, keep its start visible.
        var margin = Math.Min(6, view.Bounds.Width / 8);
        var left = Math.Max(0, start.X - margin);
        var width = Math.Min(view.Bounds.Width, Math.Max(start.X + 1, end.X) + margin - left);
        var top = Math.Max(0, start.Y - view.DefaultLineHeight / 2);
        view.MakeVisible(new Rect(left, top, width, view.DefaultLineHeight));
    }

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
