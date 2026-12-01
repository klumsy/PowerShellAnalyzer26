using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IParagraphExecutionService _paragraphExecutionService;
    private long _sourceRunIntent;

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
        await PublishSourceRunAsync(source, result.Match?.ScriptText, ExecutionKind.Selection, $"Region @{hotkeyNumber}",
            result.NeedsParse ? $"Parse {source.DisplayTitle} with F8 before running #region @{hotkeyNumber}." :
                $"No complete #region @{hotkeyNumber} found in {source.DisplayTitle}.").ConfigureAwait(false);
    }

    private PendingSourceRun? CaptureSourceRun()
    {
        if (_isDisposing || SelectedRunspace is not { IsBusy: false, IsDebuggerStopped: false } runspace ||
            SelectedDocument is not { } document) return null;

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
