using System.Collections;
using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Numerics;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private const int MaxEditableCollectionItems = 20;
    private const int MaxEditableCollectionTextLength = 4096;
    private const string CollectionChanged = "The collection, selection or runspace has changed. Reopen Edit Items from a fresh capture.";
    private readonly ConditionalWeakTable<ObjectInspectionSnapshot, CollectionEditOwner> _collectionEditOwners = new();
    private readonly ConditionalWeakTable<InspectorCollectionEditDraft, CollectionEditLease> _collectionEditLeases = new();
    private long _collectionEditWriteVersion;

    public Task<InspectorCollectionEditDraft?> OpenInspectorCollectionEditAsync(object target,
        ObjectInspectionSnapshot snapshot, string propertyName, CancellationToken cancellationToken = default) =>
        OpenCollectionSlotAsync(target, snapshot, CapturedPropertyPath.Property(CapturedPropertyPath.Root, propertyName),
            nested: false, cancellationToken);

    public Task<InspectorCollectionEditDraft?> OpenInspectorNestedCollectionEditAsync(object target,
        ObjectInspectionSnapshot snapshot, string path, CancellationToken cancellationToken = default) =>
        OpenCollectionSlotAsync(target, snapshot, path, nested: true, cancellationToken);

    private async Task<InspectorCollectionEditDraft?> OpenCollectionSlotAsync(object target,
        ObjectInspectionSnapshot snapshot, string path, bool nested, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_collectionEditOwners.TryGetValue(snapshot, out var owner) || !ReferenceEquals(owner.Target, target) ||
            owner.Slots.FirstOrDefault(slot => slot.Path == path && (slot.Entry is null) == nested) is not { } captured)
        {
            return null;
        }

        Task reservation;
        long executionVersion;
        lock (_pipelineSync)
        {
            if (_disposed || _executionRequests != 0)
            {
                return null;
            }
            executionVersion = _executionRequestVersion;
            reservation = _executionGate.WaitAsync(cancellationToken);
        }

        // A read-only Open may wait for background queries, but not cross a script admission.
        await reservation.ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                lock (_pipelineSync)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (GetCollectionEditStamp() is not { } stamp || stamp.ExecutionVersion != executionVersion ||
                        stamp.ExecutionVersion != owner.ExecutionVersion ||
                        !IsCollectionRunspaceIdle() || !OwnsCollectionEdit(snapshot, owner) ||
                        !MatchesCapturedSlot(captured))
                    {
                        return null;
                    }
                    var draft = CreateCollectionEditDraft(nested ? captured.Path : captured.Note.Name, captured.State);
                    _collectionEditLeases.Add(draft, new(snapshot, owner, captured, stamp));
                    return draft;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _executionGate.Release();
        }
    }

    public Task<InspectorCollectionEditResult> ApplyInspectorCollectionEditAsync(InspectorCollectionEditDraft draft,
        IReadOnlyList<string?> items, CancellationToken cancellationToken = default) =>
        ApplyInspectorCollectionCoreAsync(draft, items, entries: null, cancellationToken);

    public Task<InspectorCollectionEditResult> ApplyInspectorDictionaryEditAsync(InspectorCollectionEditDraft draft,
        IReadOnlyList<InspectorDictionaryEntryEdit> entries, CancellationToken cancellationToken = default) =>
        ApplyInspectorCollectionCoreAsync(draft, [], entries, cancellationToken);

    private async Task<InspectorCollectionEditResult> ApplyInspectorCollectionCoreAsync(InspectorCollectionEditDraft draft,
        IReadOnlyList<string?> items, IReadOnlyList<InspectorDictionaryEntryEdit>? entries, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_collectionEditLeases.TryGetValue(draft, out var lease))
        {
            return new(null, CollectionChanged);
        }
        if (!TryClaimCollectionEditGate())
        {
            return new(null, "Finish the running operation before applying collection changes.");
        }

        try
        {
            return await Task.Run(() => Apply(lease, draft, items, entries, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _executionGate.Release();
        }
    }

    public void DiscardInspectorCollectionEdit(InspectorCollectionEditDraft draft)
    {
        lock (_pipelineSync)
        {
            _collectionEditLeases.Remove(draft);
        }
    }

    private InspectorCollectionEditResult Apply(CollectionEditLease lease, InspectorCollectionEditDraft draft,
        IReadOnlyList<string?> items, IReadOnlyList<InspectorDictionaryEntryEdit>? entries, CancellationToken cancellationToken)
    {
        var (snapshot, owner, original, stamp) = lease;
        var state = original.State;
        if (ParseCollectionEdits(state, items, entries, cancellationToken, out var error) is not { } proposed)
            return new(null, error);
        var parsed = proposed.Values;
        object replacement = parsed;
        ObjectInspectionSnapshot? updated = null;
        IReadOnlyList<object?>? confirmedItems = null;
        InspectorCollectionReplacement? change = null;
        if (!EqualsCollectionProposal(state, proposed))
        {
            confirmedItems = Array.AsReadOnly(parsed.Cast<object?>().ToArray());
            if (proposed.Keys is { } keys)
            {
                replacement = BuildReplacementDictionary(original.RawValue, proposed, confirmedItems);
            }
            change = new(original.Container, original.Note.Name, original.RawValue, replacement);
            updated = original.Entry is not { } entry
                ? ObjectInspectionService.ReplaceCapturedNestedCollection(snapshot, change, confirmedItems, proposed.Keys)
                : replacement is IDictionary map
                    ? ObjectInspectionService.ReplaceCapturedDictionary(snapshot, entry, map, confirmedItems, proposed.Keys!)
                    : ObjectInspectionService.ReplaceCapturedArray(snapshot, entry, parsed);
            if (ReferenceEquals(updated, snapshot)) return new(null, CollectionChanged);
        }
        var updatedSlots = updated is null ? null : AdvanceCollectionEditSlots(owner, original, updated, replacement, proposed);

        // Linearize the last check and exact note assignment against new execution admission.
        lock (_pipelineSync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_collectionEditLeases.TryGetValue(draft, out var currentLease) || !ReferenceEquals(currentLease, lease) ||
                GetCollectionEditStamp() != stamp || !IsCollectionRunspaceIdle() || !OwnsCollectionEdit(snapshot, owner) ||
                !MatchesCapturedSlot(original))
            {
                _collectionEditLeases.Remove(draft);
                return new(null, CollectionChanged);
            }
            _collectionEditLeases.Remove(draft);
            if (updated is null || updatedSlots is null)
            {
                return new(snapshot, null);
            }

            original.Note.Value = replacement;
            _collectionEditOwners.Remove(snapshot);
            _collectionEditWriteVersion++;
            _collectionEditOwners.Add(updated, owner with { Slots = updatedSlots });
            updated = CaptureNestedNoteEdits(owner.Target, updated);
            if (_inspectorSnapshotOwners.TryGetValue(snapshot, out var inspectionOwner))
            {
                RememberInspectionOwner(updated, inspectionOwner);
            }
            return new(updated, null)
            {
                ConfirmedItems = confirmedItems,
                ConfirmedKeys = proposed.Keys is { } keys ? Array.AsReadOnly(keys) : null,
                Replacement = change
            };
        }
    }

    private static InspectorCollectionEditDraft CreateCollectionEditDraft(string name, CollectionEditState state) =>
        new(name, state.ElementType.Name, state.ElementType == typeof(string),
            Array.AsReadOnly(state.Values.Cast<object?>().Select(FormatCollectionItem).ToArray()))
        {
            Keys = state.Keys is { } keys ? Array.AsReadOnly(keys) : null,
            MaximumItems = MaxEditableCollectionItems,
            NewItemTypes = state.ItemTypes is null ? [] : Array.AsReadOnly(NewCollectionValueTypes.Select(type =>
                new InspectorCollectionValueType(type.Name, type == typeof(string))).ToArray()),
            ItemTypes = state.ItemTypes is { } types ? Array.AsReadOnly(types.Select(type =>
                new InspectorCollectionValueType(type.Name, type == typeof(string))).ToArray()) : null
        };

    private static CollectionEditState? ParseCollectionEdits(CollectionEditState state, IReadOnlyList<string?> items,
        IReadOnlyList<InspectorDictionaryEntryEdit>? entries, CancellationToken token, out string? error)
    {
        if (entries is not null) return ParseDictionaryEdits(state, entries, token, out error);
        error = null;
        if (state.Keys is not null && items.Count != state.Values.Length)
        {
            error = "Supply keys to change the dictionary size.";
            return null;
        }
        if (items.Count > MaxEditableCollectionItems)
        {
            error = $"Edit a collection with at most {MaxEditableCollectionItems} items.";
            return null;
        }

        var values = Array.CreateInstance(state.ElementType, items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var type = state.ItemTypes?[index] ?? state.ElementType;
            if (!TryParseCollectionItem(items[index], type, out var value))
            {
                var label = state.Keys is { } keys ? $"Value for '{keys[index]}'" : $"Item {index + 1}";
                error = $"{label} must be a valid {type.Name} value.";
                return null;
            }
            values.SetValue(value, index);
        }
        return state with { Values = values };
    }

    private static CollectionEditState? ParseMixedArrayEdits(CollectionEditState state, IReadOnlyList<InspectorArrayEntryEdit> entries,
        CancellationToken token, out string? error)
    {
        error = null;
        if (state.Keys is not null || state.ItemTypes is not { } originalTypes || entries.Count > MaxEditableCollectionItems)
        {
            error = $"Edit a captured array with at most {MaxEditableCollectionItems} items.";
            return null;
        }

        var values = new object?[entries.Count];
        var itemTypes = new Type[entries.Count];
        var sources = new HashSet<int>();
        for (var index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[index];
            var type = entry.SourceIndex is { } source
                ? (uint)source < (uint)originalTypes.Length && sources.Add(source) && entry.NewValueType is null
                    ? originalTypes[source] : null
                : NewCollectionValueTypes.FirstOrDefault(candidate => candidate.Name == (entry.NewValueType ?? nameof(String)));
            if (type is null || !TryParseCollectionItem(entry.Value, type, out values[index]))
            {
                error = $"Item {index + 1} needs a valid {type?.Name ?? "supported literal"} value and a unique source slot.";
                return null;
            }
            itemTypes[index] = type;
        }
        return state with { Values = values, ItemTypes = itemTypes };
    }

    private static bool EqualsCollectionProposal(CollectionEditState current, CollectionEditState proposed) =>
        SameCollectionValues(proposed.Values, current.Values) &&
        (proposed.Keys is { } keys ? current.Keys is { } previous && keys.SequenceEqual(previous, StringComparer.Ordinal) : current.Keys is null);

    private static CollectionEditSlot[] AdvanceCollectionEditSlots(CollectionEditOwner owner, CollectionEditSlot original,
        ObjectInspectionSnapshot updated, object replacement, CollectionEditState state)
    {
        var advanced = state with { Values = (Array)state.Values.Clone() };
        return owner.Slots.Select(slot => ReferenceEquals(slot.Container, original.Container) && ReferenceEquals(slot.Note, original.Note)
            ? slot with
        {
            Entry = slot.Entry is null ? null : updated.SummaryEntries.Single(entry => entry.Name == slot.Note.Name),
            RawValue = replacement,
            State = advanced
        } : slot).ToArray();
    }

    private bool TryClaimCollectionEditGate()
    {
        lock (_pipelineSync)
        {
            return !_disposed && _executionRequests == 0 && _executionGate.Wait(0);
        }
    }

    private bool IsCollectionRunspaceIdle() => _runspace.RunspaceStateInfo.State == RunspaceState.Opened &&
        _runspace.RunspaceAvailability == RunspaceAvailability.Available && !_runspace.Debugger.InBreakpoint;

    private CollectionEditStamp? GetCollectionEditStamp()
    {
        lock (_pipelineSync)
        {
            return !_disposed && _executionRequests == 0 ? new(_executionRequestVersion, _collectionEditWriteVersion) : null;
        }
    }

    private void RetireInspectorCollectionDrafts()
    {
        lock (_pipelineSync)
        {
            _collectionEditWriteVersion++;
        }
    }

    private bool OwnsCollectionEdit(ObjectInspectionSnapshot snapshot, CollectionEditOwner owner) =>
        _collectionEditOwners.TryGetValue(snapshot, out var current) && ReferenceEquals(owner, current);

    private void TransferCollectionEdits(ObjectInspectionSnapshot before, ObjectInspectionSnapshot after)
    {
        if (_collectionEditOwners.TryGetValue(before, out var owner))
        {
            _collectionEditOwners.Remove(before);
            _collectionEditOwners.Add(after, owner);
        }
    }

    private ObjectInspectionSnapshot CaptureCollectionEdits(object target, ObjectInspectionSnapshot snapshot, CancellationToken token = default)
    {
        if (snapshot is not { IsPreview: false, Tree: [var root] } || GetCollectionEditStamp() is not { } stamp)
        {
            return snapshot;
        }

        var entries = snapshot.SummaryEntries.ToArray();
        var slots = new List<CollectionEditSlot>();
        var changed = false;
        for (var index = 0; index < entries.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[index];
            var path = CapturedPropertyPath.Property(CapturedPropertyPath.Root, entry.Name);
            var slot = entry is { IsWritable: true, IsError: false, RawValue: { } raw } &&
                root.Children.FirstOrDefault(node => node.CapturedPath == path) is { } branch
                ? CaptureCollectionSlot(target, branch, raw, [], entry) : null;
            var editable = slot is not null;
            if (editable != entry.CanEditCollection)
            {
                changed = true;
                entries[index] = entry with { CanEditCollection = editable };
            }
            if (slot is not null) slots.Add(slot with { Entry = entries[index] });
        }
        var annotated = ReferenceEquals(root.CapturedValue?.Value, target) ? CaptureNestedCollectionSlots(root, slots, [], token) : root;
        var captured = !changed && ReferenceEquals(annotated, root) && slots.Count == 0 ? snapshot : snapshot with
        {
            SummaryEntries = changed ? Array.AsReadOnly(entries) : snapshot.SummaryEntries,
            Tree = ReferenceEquals(annotated, root) ? snapshot.Tree : [annotated]
        };
        if (slots.Count > 0) _collectionEditOwners.Add(captured, new(target, slots.ToArray(), stamp.ExecutionVersion));
        return captured;
    }

    private static bool CapturedItemsMatch(string path, ObjectInspectionNode branch, CollectionEditState state)
    {
        for (var index = 0; index < state.Values.Length; index++)
        {
            var value = state.Values.GetValue(index);
            var text = FormatCollectionItem(value);
            var node = branch.Children[index];
            if (value is float f && !float.IsFinite(f) || value is double d && !double.IsFinite(d) ||
                text is { Length: > MaxEditableCollectionTextLength } ||
                node.TypeName != (value?.GetType().Name ?? "null") ||
                node.CapturedPath != (state.Keys is { } keys
                    ? CapturedPropertyPath.DictionaryKey(path, keys[index], index)
                    : CapturedPropertyPath.Index(path, index)) || node.DisplayValue != (text ?? "<null>"))
            {
                return false;
            }
        }
        return true;
    }

    private static PSNoteProperty? ReadCollectionNote(object target, string propertyName) =>
        target is PSObject { BaseObject: PSCustomObject } bag && bag.Members["PSExtended"] is PSMemberSet extended &&
        extended.Members[propertyName] is PSNoteProperty { IsSettable: true, IsInstance: true } note &&
        note.GetType() == typeof(PSNoteProperty) && note.Name == propertyName ? note : null;

    private static bool MatchesCapturedSlot(CollectionEditSlot captured)
    {
        if (!captured.Route.All(static step => step()) ||
            !ReferenceEquals(ReadCollectionNote(captured.Container, captured.Note.Name), captured.Note) ||
            !ReferenceEquals(captured.Note.Value, captured.RawValue))
        {
            return false;
        }
        return MatchesEditableCollection(captured.RawValue, captured.State);
    }

    private static bool MatchesEditableCollection(object raw, CollectionEditState original)
    {
        if (ReadEditableCollection(raw, allowMixedArray: original.Keys is null && original.ItemTypes is not null) is not { } live)
            return false;
        if (live.ElementType != original.ElementType || !ReferenceEquals(live.Comparer, original.Comparer))
        {
            return false;
        }

        // Hashtable does not promise enumeration order, including after a same-type copy.
        if (UnwrapEditableCollection(raw) is Hashtable && live.Keys is { } liveKeys &&
            original.Keys is { } originalKeys)
        {
            return liveKeys.Length == originalKeys.Length && originalKeys.Select((key, index) =>
                Array.IndexOf(liveKeys, key) is >= 0 and var other &&
                SameCollectionValue(original.Values.GetValue(index), live.Values.GetValue(other))).All(static equal => equal);
        }

        return (live.Keys is { } keys ? original.Keys is { } previous && keys.SequenceEqual(previous, StringComparer.Ordinal)
                : original.Keys is null) && SameCollectionValues(live.Values, original.Values);
    }

    private static bool SameCollectionValues(Array leftArray, Array rightArray)
    {
        if (leftArray.Length != rightArray.Length)
        {
            return false;
        }

        for (var index = 0; index < leftArray.Length; index++)
        {
            if (!SameCollectionValue(leftArray.GetValue(index), rightArray.GetValue(index)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool SameCollectionValue(object? left, object? right) => (left, right) switch
    {
        (float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b),
        (double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b),
        _ => Equals(left, right)
    };

    private static string? FormatCollectionItem(object? item) =>
        item is IFormattable formatted ? formatted.ToString(null, CultureInfo.InvariantCulture) : item?.ToString();

    private static bool IsCollectionScalar(Type type) => !type.IsEnum && Type.GetTypeCode(type) is
        TypeCode.String or TypeCode.Boolean or TypeCode.Char or TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or
        TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or
        TypeCode.Single or TypeCode.Double or TypeCode.Decimal;

    private static bool TryParseCollectionItem(string? text, Type elementType, out object? value)
    {
        value = null;
        if (text?.Length > MaxEditableCollectionTextLength)
        {
            return false;
        }
        if (elementType == typeof(string))
        {
            value = text;
            return true;
        }
        if (text is null)
        {
            return false;
        }
        value = Type.GetTypeCode(elementType) switch
        {
            TypeCode.Boolean when bool.TryParse(text, out var boolean) => boolean,
            TypeCode.Char when char.TryParse(text, out var character) => character,
            TypeCode.Byte => Number<byte>(text),
            TypeCode.SByte => Number<sbyte>(text),
            TypeCode.Int16 => Number<short>(text),
            TypeCode.UInt16 => Number<ushort>(text),
            TypeCode.Int32 => Number<int>(text),
            TypeCode.UInt32 => Number<uint>(text),
            TypeCode.Int64 => Number<long>(text),
            TypeCode.UInt64 => Number<ulong>(text),
            TypeCode.Single => Number<float>(text, NumberStyles.Float) is float f && float.IsFinite(f) ? f : null,
            TypeCode.Double => Number<double>(text, NumberStyles.Float) is double d && double.IsFinite(d) ? d : null,
            TypeCode.Decimal => Number<decimal>(text, NumberStyles.Float),
            _ => null
        };
        return value is not null;

        static object? Number<T>(string text, NumberStyles styles = NumberStyles.Integer) where T : INumberBase<T> =>
            T.TryParse(text, styles, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private readonly record struct CollectionEditStamp(long ExecutionVersion, long WriteVersion);
    private sealed record CollectionEditOwner(object Target, CollectionEditSlot[] Slots, long ExecutionVersion);
    private sealed record CollectionEditSlot(string Path, object Container, PSNoteProperty Note, object RawValue,
        CollectionEditState State, Func<bool>[] Route, ObjectInspectionEntry? Entry = null);
    private sealed record CollectionEditState(Type ElementType, Array Values,
        string[]? Keys = null, object? Comparer = null, Type[]? ItemTypes = null);
    private sealed record CollectionEditLease(ObjectInspectionSnapshot Snapshot, CollectionEditOwner Owner,
        CollectionEditSlot Slot, CollectionEditStamp Stamp);
}
