using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Management.Automation;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private const string NestedNoteChanged = "The property or its containing object changed. Refresh Properties and reopen Set Value.";
    private readonly ConditionalWeakTable<ObjectInspectionSnapshot, NestedNoteAuthority> _nestedNoteAuthorities = new();
    private readonly ConditionalWeakTable<InspectorNestedNoteDraft, NestedNoteLease> _nestedNoteLeases = new();

    private ObjectInspectionSnapshot CaptureNestedNoteEdits(object target, ObjectInspectionSnapshot snapshot, CancellationToken token = default,
        DebuggerNestedRoot? debugger = null)
    {
        var stamp = debugger is null ? GetCollectionEditStamp() : null;
        if (snapshot is not { IsPreview: false, Tree: [var root] } ||
            !ReferenceEquals(root.CapturedValue?.Value, target) || stamp is null && debugger is null)
            return snapshot;

        var candidates = new Dictionary<string, NestedNoteSlot>(StringComparer.Ordinal);
        var steps = new List<Func<bool>>();
        var tree = Visit(root);
        if (ReferenceEquals(tree, root)) return snapshot;
        var annotated = snapshot with { Tree = [tree] };
        TransferCollectionEdits(snapshot, annotated);
        if (candidates.Count > 0)
            _nestedNoteAuthorities.Add(annotated, new(target, stamp, debugger, candidates));
        return annotated;

        ObjectInspectionNode Visit(ObjectInspectionNode parent)
        {
            token.ThrowIfCancellationRequested();
            if (parent.CapturedPath is not { } parentPath || parent.CapturedValue?.Value is not { } container)
                return parent;
            ObjectInspectionNode[]? updated = null;
            for (var index = 0; index < parent.Children.Count; index++)
            {
                var child = parent.Children[index];
                var projected = child.CanEditNestedNote ? child with { CanEditNestedNote = false } : child;
                if (child.CapturedValue?.Value is { } raw && child.CapturedPath is { } path)
                {
                    if (path == CapturedPropertyPath.Property(parentPath, child.Name) &&
                        ReadCollectionNote(container, child.Name) is { } note)
                    {
                        if (steps.Count != 0 && GetStoredNoteLiteral(raw) is { } value && note.Value is { } current &&
                            current.GetType() == raw.GetType() && SameNestedScalar(raw, current))
                        {
                            candidates.TryAdd(path, new(container, note, raw, value, steps.ToArray()));
                            projected = child with { CanEditNestedNote = true };
                        }
                        else if (child.Children.Count > 0 && ReferenceEquals(note.Value, raw))
                        {
                            steps.Add(() => ReferenceEquals(ReadCollectionNote(container, child.Name), note) && ReferenceEquals(note.Value, raw));
                            projected = Visit(projected);
                            steps.RemoveAt(steps.Count - 1);
                        }
                    }
                    else if (child.Children.Count > 0 && CaptureCollectionEdge(container, parentPath, path, index, raw) is { } stillMatches)
                    {
                        steps.Add(stillMatches);
                        projected = Visit(projected);
                        steps.RemoveAt(steps.Count - 1);
                    }
                }
                if (!ReferenceEquals(projected, child))
                {
                    updated ??= parent.Children.ToArray();
                    updated[index] = projected;
                }
            }
            return updated is null ? parent : parent with { Children = updated };
        }
    }

    private static ObjectInspectionSnapshot ClearNestedNoteAffordances(ObjectInspectionSnapshot snapshot) =>
        snapshot with { Tree = snapshot.Tree.Select(Clear).ToArray() };

    private static ObjectInspectionNode Clear(ObjectInspectionNode node) =>
        node with { CanEditNestedNote = false, Children = node.Children.Select(Clear).ToArray() };

    private DebuggerNestedRoot? CaptureDebuggerNestedRoot(DebugStopInfo stop, int frame, DebugVariableInfo local, object target)
    {
        if (frame != 0 || stop.ActiveFrameIndex != 0 || stop.IsAttachedRunspace || !TryClaimInspectorStop(stop) ||
            _currentDebugStopInfo is not { } scope || !scope.Locals.Any(row => ReferenceEquals(row, local)) ||
            !ReferenceEquals(local.RawValue, target) || FindDebuggerNestedRootVariable(local.Name, target) is not { } variable)
            return null;
        return new(stop, scope, target, variable);
    }

    private PSVariable? FindDebuggerNestedRootVariable(string name, object target) => _attachedStopDebugger is null &&
        _runspace.Debugger.GetCallStack().FirstOrDefault() is { } frame && OwnsEditableLocalScope(frame)
        ? RunWithoutBreakpoints(() => GetVerifiedDebuggerScope(1, frame))?.FirstOrDefault(variable =>
            variable.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && IsUnrestrictedLocal(variable) &&
            HasEditableLocalIdentity(variable) && ReferenceEquals(variable.Value, target)) : null;

    private bool TryMatchDebuggerNestedRoot(DebuggerNestedRoot root) => IsDebuggerNestedStopCurrent(root) &&
        FindDebuggerNestedRootVariable(root.Variable.Name, root.Target) is { } variable && SameEditableLocal(root.Variable, variable);

    private bool IsDebuggerNestedStopCurrent(DebuggerNestedRoot root) => TryClaimInspectorStop(root.Stop) &&
        ReferenceEquals(_currentDebugStopInfo, root.ScopeSnapshot) && _attachedStopDebugger is null &&
        IsUnrestrictedLocal(root.Variable) && ReferenceEquals(root.Variable.Value, root.Target);

    private static Func<bool>? CaptureCollectionEdge(object container, string parentPath, string path, int index, object expected,
        bool allowLists = false)
    {
        var raw = container is PSObject ps ? ps.BaseObject : container;
        if (raw is Array array && array.Rank == 1 && array.GetLowerBound(0) == 0 &&
            path == CapturedPropertyPath.Index(parentPath, index) && MatchesArray())
            return MatchesArray;

        if (allowLists && raw is IList list && KnownClrList.GetElementType(list.GetType()) is not null &&
            path == CapturedPropertyPath.Index(parentPath, index) && MatchesList(list))
            return () => MatchesList(list);

        if (raw is IDictionary && IsStockInspectionMap(raw.GetType()) && MatchesMap())
            return MatchesMap;
        return null;

        bool MatchesArray() => raw is Array items && index < items.Length && ReferenceEquals(items.GetValue(index), expected);

        bool MatchesList(IList items)
        {
            try { return index < items.Count && ReferenceEquals(items[index], expected); }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        bool MatchesMap()
        {
            try
            {
                // Enumerate bounded exact BCL entries; a dictionary indexer can execute a user comparer.
                var entries = ((IDictionary)raw).GetEnumerator();
                try
                {
                    for (var i = 0; i < 64 && entries.MoveNext(); i++)
                        if (entries.Key is string key && path == CapturedPropertyPath.DictionaryKey(parentPath, key, i))
                            return ReferenceEquals(entries.Value, expected);
                }
                finally { (entries as IDisposable)?.Dispose(); }
            }
            catch (InvalidOperationException) { }
            return false;
        }
    }

    private static bool IsStockInspectionMap(Type type) => type == typeof(Hashtable) || type == typeof(OrderedDictionary) ||
        type == typeof(SortedList) || type.IsGenericType && type.GetGenericTypeDefinition() is { } generic &&
        (generic == typeof(Dictionary<,>) || generic == typeof(OrderedDictionary<,>) ||
            generic == typeof(SortedDictionary<,>) || generic == typeof(SortedList<,>));

    private static string? FormatNestedNote(object value) => value switch
    {
        DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        Guid guid => guid.ToString("D"),
        TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
        _ => FormatCollectionItem(value)
    };

    internal static string? GetStoredNoteLiteral(object value) => IsDebuggerEditableScalar(value.GetType()) &&
        FormatNestedNote(value) is { } text && TryParseDebuggerScalar(text, value.GetType(), out var roundTrip) &&
        SameNestedScalar(value, roundTrip) ? text : null;

    internal static bool SameNestedScalar(object original, object? current) => (original, current) switch
    {
        (decimal a, decimal b) => decimal.GetBits(a).AsSpan().SequenceEqual(decimal.GetBits(b)),
        _ => SameEditableScalar(original, current)
    };

    public Task<InspectorNestedNoteDraft?> OpenInspectorNestedNoteEditAsync(object target, ObjectInspectionSnapshot snapshot,
        string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_nestedNoteAuthorities.TryGetValue(snapshot, out var authority) || !ReferenceEquals(authority.Target, target) ||
            !authority.Slots.TryGetValue(path, out var slot))
            return Task.FromResult<InspectorNestedNoteDraft?>(null);
        return RunNestedNoteRequest<InspectorNestedNoteDraft?>(authority, null, cancellationToken, () =>
        {
            lock (NestedNoteSync(authority))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!MatchesNestedNote(snapshot, authority, slot)) return null;
                var draft = new InspectorNestedNoteDraft(path, slot.Original.GetType().Name, slot.InitialText, slot.Original)
                { IsPausedLocal = authority.Debugger is not null };
                _nestedNoteLeases.Add(draft, new(snapshot, authority, slot));
                return draft;
            }
        });
    }

    public Task<InspectorNestedNoteEditResult> ApplyInspectorNestedNoteEditAsync(InspectorNestedNoteDraft draft, string text,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var retired = new InspectorNestedNoteEditResult(null, NestedNoteChanged);
        if (!_nestedNoteLeases.TryGetValue(draft, out var lease)) return Task.FromResult(retired);
        if (!TryParseDebuggerScalar(text, lease.Slot.Original.GetType(), out var replacement))
            return Task.FromResult(new InspectorNestedNoteEditResult(null, $"Enter a valid {draft.TypeName} literal. Expressions are not evaluated."));

        var (snapshot, authority, slot) = lease;
        return RunNestedNoteRequest(authority, retired, cancellationToken, Apply, invalidatesSignatures: true,
            onBusy: static () => new(null, "Finish the running operation before setting this property."));

        InspectorNestedNoteEditResult Apply()
        {
            var before = _objectInspection.Inspect(slot.Owner, maxDepth: 0, cancellationToken: cancellationToken, evaluateDeferred: false);
            var original = before.SummaryEntries.FirstOrDefault(entry => entry is { IsDirectNote: true, IsError: false } &&
                entry.Name == slot.Note.Name);
            lock (NestedNoteSync(authority))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_nestedNoteLeases.Remove(draft) || original is null || !MatchesNestedNote(snapshot, authority, slot)) return retired;
                if (SameNestedScalar(slot.Original, replacement)) return new(snapshot);
                slot.Note.Value = replacement;
                if (authority.Debugger is null) _collectionEditWriteVersion++;
                _nestedNoteAuthorities.Remove(snapshot);
                _collectionEditOwners.Remove(snapshot);
                _inspectorSnapshotOwners.Remove(snapshot);
            }

            var (confirmed, caption) = ObjectInspectionService.DescribeStoredScalarEdit(before, original, replacement!);
            var updated = ObjectInspectionService.ReplaceCapturedNestedScalar(snapshot, slot.Owner, confirmed, slot.Original);
            DebugStopInfo? refreshed = null;
            if (authority.Debugger is { } root)
            {
                refreshed = BuildCurrentDebugStopInfo();
                var nextRoot = refreshed is null ? null : root with { ScopeSnapshot = refreshed };
                if (nextRoot is not null && TryMatchDebuggerNestedRoot(nextRoot))
                    updated = CaptureNestedNoteEdits(authority.Target, updated, debugger: nextRoot);
                else updated = ClearNestedNoteAffordances(updated);
                updated = RememberInspectionOwner(updated, new(authority.Target, root.Stop, 0));
            }
            else
            {
                updated = CaptureNestedNoteEdits(authority.Target, CaptureCollectionEdits(authority.Target, updated));
                updated = RememberInspectionOwner(updated, new(authority.Target, null, 0));
            }
            return new(updated) { Owner = slot.Owner, PreviousOwnerSnapshot = before, Confirmed = confirmed,
                OwnerCaption = caption, RefreshedStop = refreshed };
        }
    }

    private async Task<T> RunNestedNoteRequest<T>(NestedNoteAuthority authority, T retired, CancellationToken cancellationToken,
        Func<T> action, bool invalidatesSignatures = false, Func<T>? onBusy = null)
    {
        if (authority.Debugger is { } root)
        {
            var request = TryQueueDebuggerOperation(() => RunPrivateInspectorOperation(() =>
                TryMatchDebuggerNestedRoot(root) ? action() : retired), cancellationToken,
                invalidatesSignatures: invalidatesSignatures, expectedStopId: root.Stop.StopId, onRetired: () => retired);
            return request is null ? retired : await request.ConfigureAwait(false);
        }

        if (!TryClaimCollectionEditGate()) return onBusy is null ? retired : onBusy();
        try
        {
            return await Task.Run(action, cancellationToken).ConfigureAwait(false);
        }
        finally { _executionGate.Release(); }
    }

    public void DiscardInspectorNestedNoteEdit(InspectorNestedNoteDraft draft)
    {
        if (_nestedNoteLeases.TryGetValue(draft, out var lease))
            lock (NestedNoteSync(lease.Authority)) _nestedNoteLeases.Remove(draft);
    }

    private object NestedNoteSync(NestedNoteAuthority authority) => authority.Debugger is null ? _pipelineSync : _debugSync;

    private bool MatchesNestedNote(ObjectInspectionSnapshot snapshot, NestedNoteAuthority authority, NestedNoteSlot slot) =>
        _nestedNoteAuthorities.TryGetValue(snapshot, out var currentAuthority) && ReferenceEquals(currentAuthority, authority) &&
        (authority.Debugger is { } root ? IsDebuggerNestedStopCurrent(root) :
            GetCollectionEditStamp() == authority.Stamp && IsCollectionRunspaceIdle()) && slot.Path.All(check => check()) &&
        ReferenceEquals(ReadCollectionNote(slot.Owner, slot.Note.Name), slot.Note) &&
        slot.Note.Value is { } current && current.GetType() == slot.Original.GetType() && SameNestedScalar(slot.Original, current);

    private sealed record DebuggerNestedRoot(DebugStopInfo Stop, DebugStopInfo ScopeSnapshot, object Target, PSVariable Variable);
    private sealed record NestedNoteAuthority(object Target, CollectionEditStamp? Stamp, DebuggerNestedRoot? Debugger,
        IReadOnlyDictionary<string, NestedNoteSlot> Slots);
    private sealed record NestedNoteSlot(object Owner, PSNoteProperty Note, object Original, string InitialText, Func<bool>[] Path);
    private sealed record NestedNoteLease(ObjectInspectionSnapshot Snapshot, NestedNoteAuthority Authority, NestedNoteSlot Slot);
}
