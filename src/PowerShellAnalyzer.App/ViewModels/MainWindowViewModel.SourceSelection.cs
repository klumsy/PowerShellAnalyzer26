using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IParagraphExecutionService _paragraphExecutionService;
    private long _sourceRunIntent;

    internal bool CanRunInlineSource(DocumentTabViewModel document) => !_isDisposing && ReferenceEquals(SelectedDocument, document) &&
        SelectedRunspace is { IsRetired: false, IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false };

    private bool CanRunCurrentInlineSource() => SelectedDocument is { } document && CanRunInlineSource(document);

    internal Task<ScriptSelectionRange?> SelectParagraphAsync(DocumentTabViewModel document, string text, int line, CancellationToken token) =>
        _paragraphExecutionService.SelectAsync(text, line,
            document.Outline is { } outline && outline.Revision == document.TextRevision && document.Text == text ? outline.ParagraphLayout : null, token);

    internal Task<IReadOnlyList<ScriptSelectionRange>> ExpandSourceSelectionAsync(string text, ScriptSelectionRange seed, CancellationToken token) =>
        _scriptParseService.GetSelectionExpansionAsync(text, seed, token);

    internal Task RunSelectedTextAsync(DocumentTabViewModel document, string sourceText, int start, int length, int firstLine, int lastLine)
    {
        if (!CanRunInlineSource(document) || !string.Equals(sourceText, document.Text, StringComparison.Ordinal) ||
            start < 0 || length <= 0 || start > sourceText.Length - length || SelectedRunspace is not { } runspace)
            return Task.CompletedTask;

        var text = sourceText.AsSpan(start, length);
        if (text.IsWhiteSpace()) return Task.CompletedTask;
        document.KeepOpen();
        var label = firstLine == lastLine ? $"Selection (line {firstLine})" : $"Selection (lines {firstLine}-{lastLine})";
        return RunAgainstRunspaceAsync(runspace, new ExecutionRequest(text.ToString(), ExecutionKind.Selection, label, document.SourcePath));
    }

    private Task RunSingleLineAsync()
    {
        if (CaptureSourceRun() is not { } source || ReadPhysicalLine(source.Text, source.CaretLine) is not { } text ||
            string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        return PublishSourceRunAsync(source, text, ExecutionKind.SingleLine, $"Line {source.CaretLine}", string.Empty);
    }

    private static string? ReadPhysicalLine(string text, int line)
    {
        if (line < 1) return null;
        var remaining = text.AsSpan();
        for (var current = 1; ; current++)
        {
            var delimiter = remaining.IndexOfAny('\r', '\n');
            if (current == line) return (delimiter < 0 ? remaining : remaining[..delimiter]).ToString();
            if (delimiter < 0) return null;
            var width = remaining[delimiter] == '\r' && delimiter + 1 < remaining.Length && remaining[delimiter + 1] == '\n' ? 2 : 1;
            remaining = remaining[(delimiter + width)..];
        }
    }

    private async Task RunParagraphAsync()
    {
        if (CaptureSourceRun() is not { } source) return;

        var result = await _paragraphExecutionService.ResolveAsync(source.Text, source.CaretLine,
            source.Outline?.ParagraphLayout).ConfigureAwait(false);
        await PublishSourceRunAsync(source, result.ScriptText, ExecutionKind.Paragraph, $"Paragraph {source.CaretLine}",
            result.Kind switch
            {
                ParagraphResolutionKind.Invalid => "This paragraph contains a PowerShell parse issue. Press F8 to see it.",
                ParagraphResolutionKind.NeedsParse => $"Parse {source.DisplayTitle} with F8 before running this paragraph.",
                _ => $"No runnable paragraph at line {source.CaretLine}."
            }, result.InvocationPlan).ConfigureAwait(false);
    }

    private async Task RunRegionAsync(int hotkeyNumber)
    {
        if (CaptureSourceRun() is not { } source) return;

        var result = await _regionExecutionService.ResolveAsync(source.Text, hotkeyNumber, source.Outline?.Folds).ConfigureAwait(false);
        await PublishSourceRunAsync(source, result.Match?.ScriptText, ExecutionKind.Region, $"Region @{hotkeyNumber}",
            result.NeedsParse ? $"Parse {source.DisplayTitle} with F8 before running #region @{hotkeyNumber}." :
                $"No complete #region @{hotkeyNumber} found in {source.DisplayTitle}.").ConfigureAwait(false);
    }

    private PendingSourceRun? CaptureSourceRun()
    {
        if (SelectedDocument is not { } document || !CanRunInlineSource(document) || SelectedRunspace is not { } runspace) return null;

        var revision = document.TextRevision;
        return new(Interlocked.Increment(ref _sourceRunIntent), runspace, document, revision,
            document.Text, document.CaretLine, document.SourcePath, document.DisplayTitle,
            document.Outline is { } outline && outline.Revision == revision ? outline : null);
    }

    private async Task PublishSourceRunAsync(PendingSourceRun source, string? text, ExecutionKind kind, string title, string emptyStatus,
        IParagraphInvocationPlan? paragraphPlan = null)
    {
        Task execution = Task.CompletedTask;
        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_isDisposing || Interlocked.Read(ref _sourceRunIntent) != source.Intent ||
                !ReferenceEquals(SelectedDocument, source.Document) || !ReferenceEquals(SelectedRunspace, source.Runspace) ||
                source.Document.TextRevision != source.Revision || source.Document.SourcePath != source.Path ||
                source.Runspace.IsBusy || source.Runspace.IsDebuggerStopped) return;

            if (text is null)
            {
                StatusText = emptyStatus;
                return;
            }
            source.Document.KeepOpen();
            execution = RunAgainstRunspaceAsync(source.Runspace, new ExecutionRequest(text, kind, title, source.Path,
                AddToHistory: true, ParagraphInvocationPlan: paragraphPlan));
        });
        await execution.ConfigureAwait(false);
    }

    private sealed record PendingSourceRun(long Intent, RunspaceTabViewModel Runspace, DocumentTabViewModel Document,
        long Revision, string Text, int CaretLine, string? Path, string DisplayTitle, DocumentOutline? Outline);
}
