using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public async Task<IReadOnlyList<CompletionItem>> CompletePausedEditorAsync(DebugStopInfo stop, string sourcePath,
        string editorText, int caretOffset, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long revision;
        string frozenSource;
        lock (_debugSync)
        {
            if (GetPausedEditorSourceLocked(stop, sourcePath) is not { } source)
            {
                return [];
            }
            frozenSource = source;
            revision = _pausedSignatureRevision;
        }

        var slice = await Task.Run(() => PausedEditorMemberSlice.TryCreateOverlay(frozenSource, editorText,
                caretOffset, stop.Line, stop.Column),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (slice is null)
        {
            return [];
        }

        var fragment = editorText[slice.ReceiverStart..slice.MemberEnd];
        var hasDictionaryKey = slice.ReceiverAccesses.Any(static access => access.Key is not null);
        var receiverLength = slice.ReceiverEnd - slice.ReceiverStart;
        // Complete against the captured value, not a dictionary path that the SDK would bind again.
        var input = hasDictionaryKey ? string.Concat(StoredCompletionReceiver, fragment.AsSpan(receiverLength)) : fragment;
        var delta = input.Length - fragment.Length;
        var cursor = caretOffset - slice.ReceiverStart + delta;
        var memberStart = slice.MemberStart - slice.ReceiverStart + delta;
        var receiver = slice.ReceiverName is { } name ? new VariablePath(name) : null;
        Task<IReadOnlyList<CompletionItem>>? request;
        lock (_debugSync)
        {
            if (!IsCurrentLocked())
            {
                return [];
            }

            revision = ++_pausedSignatureRevision;
            request = TryQueueDebuggerOperation<IReadOnlyList<CompletionItem>>(
                () => IsCurrent() && TryResolveReceiver(out var value) && IsCurrent()
                    ? CompleteFragment(value) : [],
                cancellationToken, expectedStopId: stop.StopId, onRetired: static () => []);
        }

        if (request is null)
        {
            return [];
        }
        var items = await request.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return IsCurrent() ? items : [];

        bool IsCurrentLocked() => revision == _pausedSignatureRevision &&
            ReferenceEquals(frozenSource, GetPausedEditorSourceLocked(stop, sourcePath));

        bool IsCurrent()
        {
            lock (_debugSync)
            {
                return IsCurrentLocked();
            }
        }

        bool TryResolveReceiver(out object? value)
        {
            value = null;
            if (receiver is null)
            {
                return true; // The admitted receiver is a type literal.
            }
            if (!TryReadStoredWatchVariable(receiver, frameIndex: 0, out value))
            {
                return false;
            }
            foreach (var access in slice.ReceiverAccesses)
            {
                if (!access.TryRead(value, out value))
                {
                    return false;
                }
            }
            return value is not null;
        }

        IReadOnlyList<CompletionItem> CompleteFragment(object? value)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CompleteInDebugger(input, cursor, cancellationToken, hasDictionaryKey ? value : null)
                .Where(item => item.Kind is CompletionKind.Property or CompletionKind.Method &&
                    item.ReplacementIndex >= memberStart && item.ReplacementIndex <= cursor &&
                    item.ReplacementLength >= cursor - item.ReplacementIndex &&
                    item.ReplacementLength <= input.Length - item.ReplacementIndex)
                .Select(item => item with { ReplacementIndex = slice.ReceiverStart + (item.ReplacementIndex - delta) })
                .ToArray();
        }
    }

    // Caller holds _debugSync. Only the exact native stop may authorize its executing source.
    private string? GetPausedEditorSourceLocked(DebugStopInfo stop, string sourcePath) =>
        !_disposed && stop is { StopId: > 0, ActiveFrameIndex: 0, IsAttachedRunspace: false, WasOwnedScriptBreakpoint: false } &&
        _attachedStopDebugger is null && IsCompletionStopCurrentLocked(stop) &&
        Path.IsPathFullyQualified(sourcePath) && SameCursorSourcePath(stop.ScriptPath, sourcePath) &&
        _currentDebugStopInfo?.CallStack.FirstOrDefault() is
            { Index: 0, HasVerifiedLocalScope: true, IsHostInfrastructure: false, DataTips.SourceText: { } captured } frame &&
        SameCursorSourcePath(frame.ScriptPath, sourcePath) ? captured : null;
}
