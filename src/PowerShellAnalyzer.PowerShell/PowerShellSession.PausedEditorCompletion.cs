using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public async Task<IReadOnlyList<CompletionItem>> CompletePausedEditorAsync(DebugStopInfo stop, string sourcePath,
        string sourceText, int caretOffset, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long revision;
        lock (_debugSync)
        {
            if (!MatchesPausedEditorSource(stop, sourcePath, sourceText))
            {
                return [];
            }
            revision = _pausedSignatureRevision;
        }

        var slice = await Task.Run(() => PausedEditorMemberSlice.TryCreate(sourceText, caretOffset, stop.Line, stop.Column),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (slice is null)
        {
            return [];
        }

        var fragment = sourceText[slice.ReceiverStart..slice.MemberEnd];
        var cursor = caretOffset - slice.ReceiverStart;
        var memberStart = slice.MemberStart - slice.ReceiverStart;
        var receiver = new VariablePath(slice.ReceiverName);
        Task<IReadOnlyList<CompletionItem>>? request;
        lock (_debugSync)
        {
            if (revision != _pausedSignatureRevision || !MatchesPausedEditorSource(stop, sourcePath, sourceText))
            {
                return [];
            }

            revision = ++_pausedSignatureRevision;
            request = TryQueueDebuggerOperation<IReadOnlyList<CompletionItem>>(
                () => IsCurrent() && TryReadStoredWatchVariable(receiver, frameIndex: 0, out var value) && value is not null
                    ? CompleteFragment() : [],
                cancellationToken, expectedStopId: stop.StopId, onRetired: static () => []);
        }

        if (request is null)
        {
            return [];
        }
        var items = await request.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return IsCurrent() ? items : [];

        bool IsCurrent()
        {
            lock (_debugSync)
            {
                return revision == _pausedSignatureRevision && MatchesPausedEditorSource(stop, sourcePath, sourceText);
            }
        }

        IReadOnlyList<CompletionItem> CompleteFragment()
        {
            // TabExpansion2 receives just the admitted variable/member expression, never the source file.
            cancellationToken.ThrowIfCancellationRequested();
            return CompleteInDebugger(fragment, cursor, cancellationToken)
                .Where(item => item.Kind is CompletionKind.Property or CompletionKind.Method &&
                    item.ReplacementIndex >= memberStart && item.ReplacementIndex <= cursor &&
                    item.ReplacementLength >= cursor - item.ReplacementIndex &&
                    item.ReplacementLength <= fragment.Length - item.ReplacementIndex)
                .Select(item => item with { ReplacementIndex = item.ReplacementIndex + slice.ReceiverStart })
                .ToArray();
        }
    }

    // Caller holds _debugSync. Match the executing file and active native frame, not just the line.
    private bool MatchesPausedEditorSource(DebugStopInfo stop, string sourcePath, string sourceText) =>
        !_disposed && stop is { StopId: > 0, ActiveFrameIndex: 0, IsAttachedRunspace: false, WasOwnedScriptBreakpoint: false } &&
        _attachedStopDebugger is null && IsCompletionStopCurrentLocked(stop) &&
        Path.IsPathFullyQualified(sourcePath) && SameCursorSourcePath(stop.ScriptPath, sourcePath) &&
        _currentDebugStopInfo?.CallStack.FirstOrDefault() is
            { Index: 0, HasVerifiedLocalScope: true, IsHostInfrastructure: false, DataTips.SourceText: { } captured } frame &&
        SameCursorSourcePath(frame.ScriptPath, sourcePath) && string.Equals(captured, sourceText, StringComparison.Ordinal);
}
