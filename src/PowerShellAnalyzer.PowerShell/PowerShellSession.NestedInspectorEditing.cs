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

    private ObjectInspectionSnapshot CaptureNestedNoteEdits(object target, ObjectInspectionSnapshot snapshot, CancellationToken token = default)
    {
        if (snapshot is not { IsPreview: false, Tree: [var root] } ||
            !ReferenceEquals(root.CapturedValue?.Value, target) || GetCollectionEditStamp() is not { } stamp)
            return snapshot;

        var candidates = new Dictionary<string, NestedNoteSlot>(StringComparer.Ordinal);
        var steps = new List<Func<bool>>();
        var tree = Visit(root);
        if (ReferenceEquals(tree, root)) return snapshot;
        var annotated = snapshot with { Tree = [tree] };
        TransferCollectionEdits(snapshot, annotated);
        if (candidates.Count > 0)
            _nestedNoteAuthorities.Add(annotated, new(target, stamp, candidates));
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
                        if (steps.Count != 0 && IsDebuggerEditableScalar(raw.GetType()) && note.Value is { } current &&
                            current.GetType() == raw.GetType() && SameNestedScalar(raw, current) && FormatNestedNote(raw) is { } value &&
                            TryParseDebuggerScalar(value, raw.GetType(), out var roundTrip) && SameNestedScalar(raw, roundTrip))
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

    private static Func<bool>? CaptureCollectionEdge(object container, string parentPath, string path, int index, object expected)
    {
        var raw = container is PSObject ps ? ps.BaseObject : container;
        if (raw is Array array && array.Rank == 1 && array.GetLowerBound(0) == 0 &&
            path == CapturedPropertyPath.Index(parentPath, index) && MatchesArray())
            return MatchesArray;

        if (raw is IDictionary && IsStockInspectionMap(raw.GetType()) && MatchesMap())
            return MatchesMap;
        return null;

        bool MatchesArray() => raw is Array items && index < items.Length && ReferenceEquals(items.GetValue(index), expected);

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

    private static bool SameNestedScalar(object original, object? current) => (original, current) switch
    {
        (decimal a, decimal b) => decimal.GetBits(a).AsSpan().SequenceEqual(decimal.GetBits(b)),
        _ => SameEditableScalar(original, current)
    };

    public async Task<InspectorNestedNoteDraft?> OpenInspectorNestedNoteEditAsync(object target, ObjectInspectionSnapshot snapshot,
        string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_nestedNoteAuthorities.TryGetValue(snapshot, out var authority) || !ReferenceEquals(authority.Target, target) ||
            !authority.Slots.TryGetValue(path, out var slot) || !TryClaimCollectionEditGate())
            return null;
        try
        {
            return await Task.Run(() =>
            {
                lock (_pipelineSync)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!MatchesNestedNote(authority, slot)) return null;
                    var draft = new InspectorNestedNoteDraft(path, slot.Original.GetType().Name, slot.InitialText, slot.Original);
                    _nestedNoteLeases.Add(draft, new(snapshot, authority, slot));
                    return draft;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { _executionGate.Release(); }
    }

    public async Task<InspectorNestedNoteEditResult> ApplyInspectorNestedNoteEditAsync(InspectorNestedNoteDraft draft, string text,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_nestedNoteLeases.TryGetValue(draft, out var lease)) return new(null, NestedNoteChanged);
        if (!TryParseDebuggerScalar(text, lease.Slot.Original.GetType(), out var replacement))
            return new(null, $"Enter a valid {draft.TypeName} literal. Expressions are not evaluated.");
        if (!TryClaimCollectionEditGate()) return new(null, "Finish the running operation before setting this property.");

        try
        {
            return await Task.Run(() =>
            {
                var (snapshot, authority, slot) = lease;
                var before = _objectInspection.Inspect(slot.Owner, maxDepth: 0, cancellationToken: cancellationToken, evaluateDeferred: false);
                var original = before.SummaryEntries.FirstOrDefault(entry => entry is { IsDirectNote: true, IsError: false } &&
                    entry.Name == slot.Note.Name);
                lock (_pipelineSync)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_nestedNoteLeases.Remove(draft) || original is null || !MatchesNestedNote(authority, slot))
                        return new InspectorNestedNoteEditResult(null, NestedNoteChanged);
                    if (SameNestedScalar(slot.Original, replacement))
                        return new InspectorNestedNoteEditResult(snapshot);
                    slot.Note.Value = replacement;
                    _collectionEditWriteVersion++;
                    _nestedNoteAuthorities.Remove(snapshot);
                    _collectionEditOwners.Remove(snapshot);
                    _inspectorSnapshotOwners.Remove(snapshot);
                }

                var (confirmed, caption) = ObjectInspectionService.DescribeStoredScalarEdit(before, original, replacement!);
                var updated = ObjectInspectionService.ReplaceCapturedNestedScalar(snapshot, slot.Owner, confirmed, slot.Original);
                updated = CaptureNestedNoteEdits(authority.Target, CaptureCollectionEdits(authority.Target, updated));
                updated = RememberInspectionOwner(updated, new(authority.Target, null, 0));
                return new InspectorNestedNoteEditResult(updated)
                {
                    Owner = slot.Owner,
                    PreviousOwnerSnapshot = before,
                    Confirmed = confirmed,
                    OwnerCaption = caption
                };
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { _executionGate.Release(); }
    }

    public void DiscardInspectorNestedNoteEdit(InspectorNestedNoteDraft draft)
    {
        lock (_pipelineSync) _nestedNoteLeases.Remove(draft);
    }

    private bool MatchesNestedNote(NestedNoteAuthority authority, NestedNoteSlot slot) =>
        GetCollectionEditStamp() == authority.Stamp && IsCollectionRunspaceIdle() && slot.Path.All(check => check()) &&
        ReferenceEquals(ReadCollectionNote(slot.Owner, slot.Note.Name), slot.Note) &&
        slot.Note.Value is { } current && current.GetType() == slot.Original.GetType() && SameNestedScalar(slot.Original, current);

    private sealed record NestedNoteAuthority(object Target, CollectionEditStamp Stamp, IReadOnlyDictionary<string, NestedNoteSlot> Slots);
    private sealed record NestedNoteSlot(object Owner, PSNoteProperty Note, object Original, string InitialText, Func<bool>[] Path);
    private sealed record NestedNoteLease(ObjectInspectionSnapshot Snapshot, NestedNoteAuthority Authority, NestedNoteSlot Slot);
}
