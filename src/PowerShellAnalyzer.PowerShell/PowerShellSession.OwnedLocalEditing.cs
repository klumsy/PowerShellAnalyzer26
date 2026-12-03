using System.Management.Automation;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private readonly ConditionalWeakTable<InspectorCollectionEditDraft, OwnedLocalCollectionDraft> _ownedLocalCollectionDrafts = new();
    private readonly ConditionalWeakTable<InspectorNestedNoteDraft, OwnedLocalNoteDraft> _ownedLocalNoteDrafts = new();
    private Dictionary<DebugCapturedLocalMember, DebuggerLocalStructureCapture.StoredNote>? _ownedLocalNotes;

    internal Task<InspectorNestedNoteDraft?> OpenOwnedLocalNoteAsync(OwnedDebugLease lease, long stopId, int frameIndex,
        DebugVariableInfo local, DebugCapturedLocalMember member, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (frameIndex != 0 || !member.CanSetValue || member.WatchSuffix is null ||
            local.CapturedStructure?.ContainsMember(member) != true)
            return Task.FromResult<InspectorNestedNoteDraft?>(null);

        return WithOwnedLocalAsync<InspectorNestedNoteDraft?>(lease, stopId, local, token, null, target =>
        {
            lock (_debugSync)
            {
                token.ThrowIfCancellationRequested();
                if (!TryClaimOwnedLocal(lease, stopId, local, out _, out _) ||
                    _ownedLocalNotes is not { } notes || !notes.TryGetValue(member, out var note) || !note.Matches(target.Variable.Value))
                    return null;

                var draft = new InspectorNestedNoteDraft("$" + local.Name + member.WatchSuffix, note.Original.GetType().Name,
                    note.InitialText, note.Original) { IsPausedLocal = true };
                _ownedLocalNoteDrafts.Add(draft, new(lease, stopId, local, note));
                return draft;
            }
        });
    }

    internal Task<DebuggerLocalEditResult> ApplyOwnedLocalNoteAsync(OwnedDebugLease lease, InspectorNestedNoteDraft draft,
        string literal, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_ownedLocalNoteDrafts.TryGetValue(draft, out var owner) || !ReferenceEquals(owner.Lease, lease))
            return Task.FromResult(RetiredLocalEdit);

        return WithOwnedLocalAsync(lease, owner.StopId, owner.Local, token, RetiredLocalEdit, target =>
        {
            var note = owner.Note;
            lock (_debugSync)
            {
                token.ThrowIfCancellationRequested();
                if (!TryClaimOwnedLocal(lease, owner.StopId, owner.Local, out _, out _) ||
                    !_ownedLocalNoteDrafts.TryGetValue(draft, out _))
                    return RetiredLocalEdit;
                if (!note.Matches(target.Variable.Value))
                {
                    _ownedLocalNoteDrafts.Remove(draft);
                    return new(false, "The property or its containing object changed. Step to refresh Locals.");
                }
                if (!TryParseDebuggerScalar(literal, note.Original.GetType(), out var value))
                    return new(false, $"Enter a valid {draft.TypeName} literal. Expressions are not evaluated.");

                _ownedLocalNoteDrafts.Remove(draft);
                if (SameNestedScalar(note.Original, value)) return new(true);
                note.Note.Value = value;
            }
            return RefreshOwnedLocalStop(target);
        });
    }

    internal void DiscardOwnedLocalNote(OwnedDebugLease lease, InspectorNestedNoteDraft draft)
    {
        lock (_debugSync)
        {
            if (_ownedLocalNoteDrafts.TryGetValue(draft, out var owner) && ReferenceEquals(owner.Lease, lease))
                _ownedLocalNoteDrafts.Remove(draft);
        }
    }

    internal Task<DebuggerLocalEditResult> SetOwnedLocalValueAsync(OwnedDebugLease lease, long stopId, int frameIndex,
        DebugVariableInfo local, string literal, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (frameIndex != 0 || !local.CanSetValue || local.RawValue is not { } before ||
            !IsDebuggerEditableScalar(before.GetType()))
            return Task.FromResult(RetiredLocalEdit);

        return WithOwnedLocalAsync(lease, stopId, local, token, RetiredLocalEdit, target =>
        {
            if (!CanEditDebuggerLocal(target.Variable, local)) return RetiredLocalEdit;
            if (!TryParseDebuggerScalar(literal, before.GetType(), out var value))
                return new(false, $"Enter a valid {before.GetType().Name} literal.");

            return CommitOwnedLocalEdit(target, SameEditableScalar(before, value) ? null : value,
                () => SameEditableScalar(before, target.Variable.Value), token);
        });
    }

    internal Task<InspectorCollectionEditDraft?> OpenOwnedLocalCollectionAsync(OwnedDebugLease lease, long stopId, int frameIndex,
        DebugVariableInfo local, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (frameIndex != 0 || !local.CanEditCollection) return Task.FromResult<InspectorCollectionEditDraft?>(null);

        return WithOwnedLocalAsync<InspectorCollectionEditDraft?>(lease, stopId, local, token, null, target =>
        {
            if (!MatchesDebuggerLocalCollection(target.Variable, target.Slot)) return null;
            var draft = CreateCollectionEditDraft("$" + local.Name, target.Slot.Collection!);
            lock (_debugSync)
            {
                token.ThrowIfCancellationRequested();
                if (!TryClaimOwnedLocal(lease, stopId, local, out _, out _)) return null;
                _ownedLocalCollectionDrafts.Add(draft, new(lease, stopId, local, target.Slot));
            }
            return draft;
        });
    }

    internal Task<DebuggerLocalEditResult> ApplyOwnedLocalCollectionAsync(OwnedDebugLease lease, InspectorCollectionEditDraft draft,
        InspectorCollectionEditSubmission submission, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_ownedLocalCollectionDrafts.TryGetValue(draft, out var owner) || !ReferenceEquals(owner.Lease, lease))
            return Task.FromResult(RetiredLocalEdit);

        return WithOwnedLocalAsync(lease, owner.StopId, owner.Local, token, RetiredLocalEdit, target =>
        {
            if (!ReferenceEquals(owner.Slot, target.Slot)) return RetiredLocalEdit;
            if (!TryBuildDebuggerCollectionReplacement(target.Slot, submission, token, out var replacement, out var error))
                return new(false, error);

            return CommitOwnedLocalEdit(target, replacement, () => MatchesDebuggerLocalCollection(target.Variable, target.Slot), token, draft);
        });
    }

    internal void DiscardOwnedLocalCollection(OwnedDebugLease lease, InspectorCollectionEditDraft draft)
    {
        lock (_debugSync)
        {
            if (_ownedLocalCollectionDrafts.TryGetValue(draft, out var owner) && ReferenceEquals(owner.Lease, lease))
                _ownedLocalCollectionDrafts.Remove(draft);
        }
    }

    private bool TryClaimOwnedLocal(OwnedDebugLease lease, long stopId, DebugVariableInfo local,
        out DebugStopInfo stop, out DebuggerLocalEditSlot slot)
    {
        if (OwnsRunningInvocation(lease) && _debugResumeSource?.Task.IsCompleted == false &&
            _completionDebugStop is { ActiveFrameIndex: 0, IsAttachedRunspace: false } current && current.StopId == stopId &&
            _debuggerLocalEditSlots?.TryGetValue(local, out var captured) == true)
        {
            stop = current;
            slot = captured;
            return true;
        }

        stop = null!;
        slot = null!;
        return false;
    }

    private Task<T> WithOwnedLocalAsync<T>(OwnedDebugLease lease, long stopId, DebugVariableInfo local,
        CancellationToken token, T retired, Func<OwnedLocalTarget, T> operation)
    {
        lock (_debugSync)
        {
            if (!TryClaimOwnedLocal(lease, stopId, local, out _, out _) || lease.Invocation.HasPausedEvaluation)
                return Task.FromResult(retired);

            var request = new DebuggerRequest<T>(RunAtStop, token, () => retired);
            _debugCommandQueue.Enqueue(request);
            return request.Completion.Task;
        }

        T RunAtStop()
        {
            DebugStopInfo original;
            DebuggerLocalEditSlot slot;
            lock (_debugSync)
            {
                if (!TryClaimOwnedLocal(lease, stopId, local, out original, out slot) || lease.Invocation.HasPausedEvaluation)
                    return retired;
                lease.Invocation.EditingLocal = true;
            }

            try
            {
                return RunPrivateInspectorOperation(() =>
                {
                    var debugger = _runspace.Debugger;
                    if (debugger.GetDebuggerStopArgs() is not { } args || debugger.GetCallStack().FirstOrDefault() is not { } active ||
                        !OwnsEditableLocalScope(active))
                        return retired;

                    var variable = GetVerifiedDebuggerScope(1, active)?.FirstOrDefault(candidate =>
                        candidate.Name.Equals(local.Name, StringComparison.OrdinalIgnoreCase) &&
                        SameEditableLocal(slot.Variable, candidate) && IsUnrestrictedLocal(candidate));
                    return variable is null ? retired : operation(new(lease, original, local, slot, args, variable));
                });
            }
            finally
            {
                lock (_debugSync)
                    lease.Invocation.EditingLocal = false;
            }
        }
    }

    private DebuggerLocalEditResult CommitOwnedLocalEdit(OwnedLocalTarget target, object? replacement, Func<bool> matchesOriginal,
        CancellationToken token, InspectorCollectionEditDraft? draft = null)
    {
        lock (_debugSync)
        {
            token.ThrowIfCancellationRequested();
            if (!TryClaimOwnedLocal(target.Lease, target.Stop.StopId, target.Local, out _, out var current) ||
                !ReferenceEquals(current, target.Slot) || draft is not null && !_ownedLocalCollectionDrafts.TryGetValue(draft, out _))
                return RetiredLocalEdit;
            if (!matchesOriginal())
                return new(false, "The stored value changed after this capture. Step to refresh Locals before editing it.");

            try
            {
                if (replacement is not null) target.Variable.Value = replacement;
            }
            catch (Exception error) when (error is RuntimeException or InvalidCastException)
            {
                return new(false, error.Message);
            }

            if (draft is not null) _ownedLocalCollectionDrafts.Remove(draft);
            if (replacement is null) return new(true);
        }

        return RefreshOwnedLocalStop(target);
    }

    private DebuggerLocalEditResult RefreshOwnedLocalStop(OwnedLocalTarget target)
    {
        var scopes = new Dictionary<int, PSVariable[]>();
        // Keep native slots inside this callback and publish a new detached view of the same stop.
        var snapshot = BuildDebugStopInfo(target.Args, null, newStop: false, readOnlySnapshot: true, ownedWatchScopes: scopes);
        var refreshed = target.Stop with { CallStack = snapshot.CallStack, Locals = snapshot.Locals };
        lock (_debugSync)
        {
            _currentDebugStopInfo = _completionDebugStop = refreshed;
            _ownedWatchScopes = scopes;
            _ownedLocalCollectionDrafts.Clear();
            _ownedLocalNoteDrafts.Clear();
        }
        return new(true, RefreshedStop: refreshed);
    }

    private sealed record OwnedLocalTarget(OwnedDebugLease Lease, DebugStopInfo Stop, DebugVariableInfo Local,
        DebuggerLocalEditSlot Slot, DebuggerStopEventArgs Args, PSVariable Variable);

    private sealed record OwnedLocalCollectionDraft(OwnedDebugLease Lease, long StopId, DebugVariableInfo Local, DebuggerLocalEditSlot Slot);
    private sealed record OwnedLocalNoteDraft(OwnedDebugLease Lease, long StopId, DebugVariableInfo Local,
        DebuggerLocalStructureCapture.StoredNote Note);
}
