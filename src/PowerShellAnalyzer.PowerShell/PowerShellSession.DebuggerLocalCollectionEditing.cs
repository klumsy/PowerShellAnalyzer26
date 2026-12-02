using System.Management.Automation;
using System.Reflection;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static readonly Type? TupleLocalType = typeof(PSVariable).Assembly.GetType("System.Management.Automation.LocalVariable");
    private const BindingFlags TupleFieldBinding = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private static readonly FieldInfo? LocalTupleField = TupleLocalType?.GetField("_tuple", TupleFieldBinding);
    private static readonly FieldInfo? LocalTupleIndexField = TupleLocalType?.GetField("_tupleSlot", TupleFieldBinding);
    private readonly ConditionalWeakTable<InspectorCollectionEditDraft, DebuggerCollectionLease> _debuggerCollectionLeases = new();

    private static CollectionEditState? CaptureDebuggerLocalCollection(PSVariable variable, DebugVariableInfo local)
    {
        if (local.RawValue is not { } raw || !ReferenceEquals(variable.Value, raw) ||
            variable.GetType() != typeof(PSVariable) && TupleIdentity(variable) is null ||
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
            if (!TryClaimCollectionLocal(stop, local, out var slot, out var frame)) return null;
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
            if (!TryClaimCollectionLocal(lease.Stop, lease.Local, out var slot, out var frame) || !ReferenceEquals(slot, lease.Slot))
            {
                DiscardDebuggerLocalCollection(draft);
                return RetiredLocalEdit;
            }
            return RunPrivateInspectorOperation(() =>
            {
                var state = slot.Collection!;
                var mixedArray = state.Keys is null && state.ItemTypes is not null;
                if ((state.Keys is not null) != (submission.DictionaryEntries is not null) ||
                    mixedArray != (submission.MixedArrayEntries is not null))
                    return new DebuggerLocalEditResult(false, "The submitted items do not match this collection.");
                var proposed = submission.MixedArrayEntries is { } mixedItems
                    ? ParseMixedArrayEdits(state, mixedItems, cancellationToken, out var error)
                    : ParseCollectionEdits(state, submission.Values, submission.DictionaryEntries, cancellationToken, out error);
                if (proposed is null)
                    return new DebuggerLocalEditResult(false, error);
                var changed = !EqualsCollectionProposal(state, proposed);
                object? replacement = !changed ? null : proposed.Keys is null ? proposed.Values :
                    BuildReplacementDictionary(lease.Local.RawValue!, proposed, proposed.Values.Cast<object?>().ToArray());
                var variable = FindCurrentCollectionVariable(frame, lease.Local, slot);
                cancellationToken.ThrowIfCancellationRequested();
                if (variable is null || !TryClaimInspectorStop(lease.Stop) || !_debuggerCollectionLeases.Remove(draft))
                    return RetiredLocalEdit;
                if (!changed) return new DebuggerLocalEditResult(true);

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

    private bool TryClaimCollectionLocal(DebugStopInfo stop, DebugVariableInfo local, out DebuggerLocalEditSlot slot,
        out CallStackFrame frame)
    {
        if (TryClaimInspectorStop(stop) && _currentDebugStopInfo is { ActiveFrameIndex: 0, IsAttachedRunspace: false } &&
            _debuggerLocalEditSlots?.TryGetValue(local, out var current) == true && current.Collection is not null &&
            _runspace.Debugger.GetCallStack().FirstOrDefault() is { } active && OwnsEditableLocalScope(active))
        {
            slot = current;
            frame = active;
            return true;
        }
        slot = null!;
        frame = null!;
        return false;
    }

    private PSVariable? FindCurrentCollectionVariable(CallStackFrame frame, DebugVariableInfo local, DebuggerLocalEditSlot slot) =>
        GetVerifiedDebuggerScope(1, frame)?.FirstOrDefault(candidate =>
            candidate.Name.Equals(local.Name, StringComparison.OrdinalIgnoreCase) && IsUnrestrictedLocal(candidate) &&
            SameCollectionLocal(slot.Variable, candidate) && ReferenceEquals(local.RawValue, candidate.Value) &&
            MatchesEditableCollection(local.RawValue!, slot.Collection!));

    private static bool SameCollectionLocal(PSVariable original, PSVariable candidate)
    {
        if (ReferenceEquals(original, candidate)) return true;
        // PowerShell enumerates a fresh LocalVariable wrapper for each query. Match the native
        // tuple and slot, never just the name. Unknown SDK layouts leave tuple-backed locals read-only.
        return TupleIdentity(original) is { } before && TupleIdentity(candidate) is { } now &&
            ReferenceEquals(before.Tuple, now.Tuple) && before.Index == now.Index;
    }

    private static (object Tuple, int Index)? TupleIdentity(PSVariable variable) =>
        variable.GetType() == TupleLocalType && LocalTupleField?.GetValue(variable) is { } tuple &&
        LocalTupleIndexField?.GetValue(variable) is int index
            ? (tuple, index) : null;

    private sealed record DebuggerCollectionLease(DebugStopInfo Stop, DebugVariableInfo Local, DebuggerLocalEditSlot Slot);
}
