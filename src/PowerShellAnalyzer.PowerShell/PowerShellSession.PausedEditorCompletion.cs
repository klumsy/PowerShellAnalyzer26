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

        var (key, member) = await Task.Run(() =>
        {
            if (PausedEditorMemberSlice.ParseFrozenSource(frozenSource) is not { } script)
            {
                return (null, null);
            }

            var key = PausedIndexKeySlice.TryCreateOverlay(script, frozenSource, editorText, caretOffset, stop.Line, stop.Column);
            return (key, key is null ? PausedEditorMemberSlice.TryCreateOverlay(frozenSource, editorText, caretOffset, stop.Line,
                stop.Column, script) : null);
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (key is null && member is null)
        {
            return [];
        }

        Task<IReadOnlyList<CompletionItem>>? request;
        lock (_debugSync)
        {
            if (!IsCurrentLocked())
            {
                return [];
            }

            revision = ++_pausedSignatureRevision;
            request = TryQueueDebuggerOperation<IReadOnlyList<CompletionItem>>(
                CompleteSlot,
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

        IReadOnlyList<CompletionItem> CompleteSlot()
        {
            if (!IsCurrent())
            {
                return [];
            }

            return key is not null ? CapturePausedIndexKeys(key, cancellationToken) : CompleteMember(member!);
        }

        IReadOnlyList<CompletionItem> CompleteMember(PausedEditorMemberSlice slice)
        {
            object? value = null;
            if (slice.ReceiverName is { } name && (!TryResolveStoredCompletionReceiver(name, slice.ReceiverAccesses, out value) || value is null))
            {
                return [];
            }

            var fragment = editorText[slice.ReceiverStart..slice.MemberEnd];
            var hasDictionaryKey = slice.ReceiverAccesses.Any(static access => access.Key is not null);
            // Complete against the captured value, not a dictionary path that the SDK would bind again.
            var input = hasDictionaryKey
                ? string.Concat(StoredCompletionReceiver, fragment.AsSpan(slice.ReceiverEnd - slice.ReceiverStart)) : fragment;
            var delta = input.Length - fragment.Length;
            var cursor = caretOffset - slice.ReceiverStart + delta;
            var memberStart = slice.MemberStart - slice.ReceiverStart + delta;
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent())
            {
                return [];
            }
            return CompleteInDebugger(input, cursor, cancellationToken, hasDictionaryKey ? value : null)
                .Where(item => item.Kind is CompletionKind.Property or CompletionKind.Method &&
                    item.ReplacementIndex >= memberStart && item.ReplacementIndex <= cursor &&
                    item.ReplacementLength >= cursor - item.ReplacementIndex &&
                    item.ReplacementLength <= input.Length - item.ReplacementIndex)
                .Select(item => item with { ReplacementIndex = slice.ReceiverStart + (item.ReplacementIndex - delta) })
                .ToArray();
        }
    }

    private IReadOnlyList<CompletionItem> CapturePausedIndexKeys(PausedIndexKeySlice key, CancellationToken token)
    {
        if (key.Receiver is not { } receiver || !TryResolveStoredCompletionReceiver(receiver.Name, receiver.Accesses, out var value))
        {
            return [];
        }

        var rows = new List<CompletionItem>();
        foreach (var name in KnownStringDictionary.CaptureStoredKeys(value is PSObject wrapped ? wrapped.BaseObject : value))
        {
            token.ThrowIfCancellationRequested();
            if (name.StartsWith(key.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(new(IndexKeyCompletion.QuoteKey(name), name, "Stored dictionary key", key.Start, key.Length, CompletionKind.Property));
            }
        }
        return rows;
    }

    private bool TryResolveStoredCompletionReceiver(string name, IReadOnlyList<StoredDebuggerAccess> accesses, out object? value)
    {
        if (!TryReadStoredWatchVariable(new VariablePath(name), frameIndex: 0, out value))
        {
            return false;
        }

        foreach (var access in accesses)
        {
            if (!access.TryRead(value, out value))
            {
                return false;
            }
        }
        return true;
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
