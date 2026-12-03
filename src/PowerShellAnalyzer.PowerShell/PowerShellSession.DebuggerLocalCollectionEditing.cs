using System.Management.Automation;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private readonly ConditionalWeakTable<InspectorCollectionEditDraft, DebuggerCollectionLease> _debuggerCollectionLeases = new();

    private static CollectionEditState? CaptureDebuggerLocalCollection(PSVariable variable, DebugVariableInfo local)
    {
        if (local.RawValue is not { } raw ||
            !HasEditableLocalIdentity(variable) ||
            ReadEditableCollection(raw, allowMixedArray: true) is not { } state)
            return null;

        for (var index = 0; index < state.Values.Length; index++)
        {
            var type = state.ItemTypes?[index] ?? state.ElementType;
            var value = state.Values.GetValue(index);
            if (!TryParseCollectionItem(FormatCollectionItem(value), type, out var parsed) || !SameCollectionValue(value, parsed))
                return null;
        }
        return state;
    }

    public Task<InspectorCollectionEditDraft?> OpenDebuggerLocalCollectionAsync(DebugStopInfo stop, int frameIndex,
        DebugVariableInfo local, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (stop.StopId == 0 || stop.IsAttachedRunspace || frameIndex != 0 || !local.CanEditCollection)
            return Task.FromResult<InspectorCollectionEditDraft?>(null);

        return TryQueueDebuggerOperation<InspectorCollectionEditDraft?>(() =>
        {
            if (!TryClaimEditableDebuggerLocal(stop, local, out var slot, out var frame) || slot.Collection is null) return null;
            return RunPrivateInspectorOperation(() =>
            {
                if (FindCurrentCollectionVariable(frame, local, slot) is null) return null;
                cancellationToken.ThrowIfCancellationRequested();
                var draft = CreateCollectionEditDraft("$" + local.Name, slot.Collection!);
                _debuggerCollectionLeases.Add(draft, new(stop, local, slot));
                return draft;
            });
        }, cancellationToken, expectedStopId: stop.StopId, onRetired: static () => null)
            ?? Task.FromResult<InspectorCollectionEditDraft?>(null);
    }

    public Task<DebuggerLocalEditResult> ApplyDebuggerLocalCollectionAsync(InspectorCollectionEditDraft draft,
        InspectorCollectionEditSubmission submission, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_debuggerCollectionLeases.TryGetValue(draft, out var lease)) return Task.FromResult(RetiredLocalEdit);

        return TryQueueDebuggerOperation(() =>
        {
            if (!TryClaimEditableDebuggerLocal(lease.Stop, lease.Local, out var slot, out var frame) || !ReferenceEquals(slot, lease.Slot))
            {
                DiscardDebuggerLocalCollection(draft);
                return RetiredLocalEdit;
            }
            return RunPrivateInspectorOperation(() =>
            {
                if (!TryBuildDebuggerCollectionReplacement(slot, submission, cancellationToken, out var replacement, out var error))
                    return new DebuggerLocalEditResult(false, error);
                var variable = FindCurrentCollectionVariable(frame, lease.Local, slot);
                cancellationToken.ThrowIfCancellationRequested();
                if (variable is null || !TryClaimInspectorStop(lease.Stop) || !_debuggerCollectionLeases.Remove(draft))
                    return RetiredLocalEdit;
                if (replacement is null) return new DebuggerLocalEditResult(true);

                RetireInspectorCollectionDrafts();
                try
                {
                    variable.Value = replacement;
                }
                catch (Exception ex) when (ex is RuntimeException or InvalidCastException)
                {
                    return new DebuggerLocalEditResult(false, ex.Message);
                }
                return new DebuggerLocalEditResult(true, RefreshedStop: BuildCurrentDebugStopInfo());
            });
        }, cancellationToken, invalidatesSignatures: true, expectedStopId: lease.Stop.StopId, onRetired: static () => RetiredLocalEdit)
            ?? Task.FromResult(RetiredLocalEdit);
    }

    public void DiscardDebuggerLocalCollection(InspectorCollectionEditDraft draft) => _debuggerCollectionLeases.Remove(draft);

    private PSVariable? FindCurrentCollectionVariable(CallStackFrame frame, DebugVariableInfo local, DebuggerLocalEditSlot slot) =>
        GetVerifiedDebuggerScope(1, frame)?.FirstOrDefault(candidate =>
            candidate.Name.Equals(local.Name, StringComparison.OrdinalIgnoreCase) && IsUnrestrictedLocal(candidate) &&
            SameEditableLocal(slot.Variable, candidate) && MatchesDebuggerLocalCollection(candidate, slot));

    private static bool MatchesDebuggerLocalCollection(PSVariable variable, DebuggerLocalEditSlot slot) =>
        slot is { OriginalCollection: { } original, Collection: { } shape } &&
        ReferenceEquals(original, variable.Value) && MatchesEditableCollection(original, shape);

    private static bool TryBuildDebuggerCollectionReplacement(DebuggerLocalEditSlot slot,
        InspectorCollectionEditSubmission submission, CancellationToken token, out object? replacement, out string? error)
    {
        replacement = null;
        var state = slot.Collection!;
        var mixedArray = state.Keys is null && state.ItemTypes is not null;
        if ((state.Keys is not null) != (submission.DictionaryEntries is not null) ||
            mixedArray != (submission.MixedArrayEntries is not null))
        {
            error = "The submitted items do not match this collection.";
            return false;
        }

        var proposed = submission.MixedArrayEntries is { } mixedItems
            ? ParseMixedArrayEdits(state, mixedItems, token, out error)
            : ParseCollectionEdits(state, submission.Values, submission.DictionaryEntries, token, out error);
        if (proposed is null) return false;
        if (!EqualsCollectionProposal(state, proposed))
            replacement = proposed.Keys is null ? proposed.Values :
                BuildReplacementDictionary(slot.OriginalCollection!, proposed, proposed.Values.Cast<object?>().ToArray());
        return true;
    }

    private sealed record DebuggerCollectionLease(DebugStopInfo Stop, DebugVariableInfo Local, DebuggerLocalEditSlot Slot);
}
