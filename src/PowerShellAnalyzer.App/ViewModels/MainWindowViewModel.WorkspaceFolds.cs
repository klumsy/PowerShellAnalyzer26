using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _restoredOutlineRequest;

    private static WorkspaceTabFolds? CaptureTabFolds(string text, long revision, DocumentOutlineViewState? primary,
        DocumentOutlineViewState? secondary, ref int remaining)
    {
        if (remaining <= 0 || text.Length > WorkspaceSession.MaxDocumentCharacters) return null;
        var left = CapturePane(primary, revision, text.Length, remaining);
        var right = CapturePane(secondary, revision, text.Length, remaining - left.Length);
        var count = left.Length + right.Length;
        if (count == 0) return null;
        remaining -= count;
        return new(HashSource(text), left, right);

        static WorkspaceFoldAnchor[] CapturePane(DocumentOutlineViewState? pane, long revision, int length, int available) =>
            pane is { } state && state.Revision == revision && available > 0
                ? state.Collapsed.Where(fold => (uint)fold.Offset < (uint)length).OrderBy(fold => fold.Offset)
                    .ThenBy(fold => fold.Kind).Take(Math.Min(available, WorkspaceTabFolds.MaxPerPane))
                    .Select(fold => new WorkspaceFoldAnchor(fold.Offset, fold.Kind)).ToArray()
                : [];
    }

    private static void RestoreTabFolds(DocumentTabViewModel document, WorkspaceTabFolds? folds)
    {
        if (folds is not { } saved || !saved.IsUsable() || document.Text.Length > WorkspaceSession.MaxDocumentCharacters ||
            !string.Equals(HashSource(document.Text), saved.SourceHash, StringComparison.OrdinalIgnoreCase)) return;
        document.SetOutlineViewState(false, ReadPane(saved.Primary));
        document.SetOutlineViewState(true, ReadPane(saved.Secondary));

        HashSet<(int, ScriptFoldKind)> ReadPane(IReadOnlyList<WorkspaceFoldAnchor> pane) =>
            pane.Where(fold => fold.Offset < document.Text.Length).Select(fold => (fold.Offset, fold.Kind)).ToHashSet();
    }

    private void QueueRestoredOutline()
    {
        CancelRestoredOutline();
        if (_isDisposing || !AutoParse || SelectedDocument is not { AwaitingFirstRestoredParse: true } document ||
            document.Outline?.Revision == document.TextRevision ||
            (document.PrimaryOutlineViewState?.Revision != document.TextRevision &&
                document.SecondaryOutlineViewState?.Revision != document.TextRevision)) return;

        var request = _restoredOutlineRequest = new CancellationTokenSource();
        _ = LoadRestoredOutlineAsync(document, document.Text, document.TextRevision, request);
    }

    private void CancelRestoredOutline()
    {
        var previous = _restoredOutlineRequest;
        _restoredOutlineRequest = null;
        previous?.Cancel();
    }

    private async Task LoadRestoredOutlineAsync(DocumentTabViewModel document, string text, long revision,
        CancellationTokenSource request)
    {
        try
        {
            // Persisted offsets are hints only. Rebuild trusted folds through the source-only
            // parser. This must not trigger dependency resolution or publish parse diagnostics.
            var result = await _scriptParseService.ParseWorkspaceSourceAsync(text, request.Token).ConfigureAwait(false);
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (result is not null && !_isDisposing && ReferenceEquals(_restoredOutlineRequest, request) &&
                    !request.IsCancellationRequested && AutoParse && ReferenceEquals(SelectedDocument, document) &&
                    document.AwaitingFirstRestoredParse && document.TextRevision == revision)
                {
                    document.SetOutline(new([], result.Folds, result.HasIncompleteInput));
                    document.SetParseFeedback("Restored folds without resolving dependencies. Press F8 to parse.", []);
                }
            });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception)
        {
            // Folding hints are optional. An explicit parse still works when this read is unavailable.
        }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_restoredOutlineRequest, request)) _restoredOutlineRequest = null;
                request.Dispose();
            });
        }
    }
}
