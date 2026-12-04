using System.Management.Automation;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private const string StoredNoteChanged = "The stored property changed. Refresh Properties and try again.";
    private readonly ConditionalWeakTable<ObjectInspectionSnapshot, StoredInspectorAuthority> _storedInspectorAuthorities = new();
    private readonly ConditionalWeakTable<InspectorStoredEdit, StoredInspectorUndo> _storedInspectorUndos = new();

    private void CaptureStoredInspectorEdits(object target, ObjectInspectionSnapshot snapshot)
    {
        if (snapshot.IsPreview || GetCollectionEditStamp() is not { } stamp) return;
        var slots = new Dictionary<string, StoredInspectorSlot>(StringComparer.Ordinal);
        foreach (var entry in snapshot.SummaryEntries)
        {
            if (entry is { IsDirectNote: true, IsWritable: true, IsError: false, RawValue: { } original, ValueType: { } type } &&
                (IsCollectionScalar(type) || type.IsEnum) && ReadStoredInspectorNote(target, entry.Name) is { } note &&
                SameStoredInspectorScalar(original, note.Value))
                slots.TryAdd(entry.Name, new(note, original, type));
        }
        if (slots.Count > 0) _storedInspectorAuthorities.AddOrUpdate(snapshot, new(target, stamp, slots));
    }

    public Task<InspectorStoredEdit?> SetCapturedInspectorNoteAsync(object target, ObjectInspectionSnapshot snapshot,
        string propertyName, object? value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_storedInspectorAuthorities.TryGetValue(snapshot, out var authority) || !ReferenceEquals(authority.Target, target) ||
            !authority.Slots.TryGetValue(propertyName, out var slot) || value?.GetType() != slot.Type)
            return Task.FromException<InspectorStoredEdit?>(new InvalidOperationException(StoredNoteChanged));

        return RunStoredInspectorWriteAsync<InspectorStoredEdit?>(cancellationToken, () =>
        {
            if (!Matches(target, slot, slot.Original, authority.Stamp)) throw new InvalidOperationException(StoredNoteChanged);
            if (SameStoredInspectorScalar(slot.Original, value)) return null;
            slot.Note.Value = value;
            _collectionEditWriteVersion++;
            var edit = new InspectorStoredEdit(propertyName);
            var stamp = new CollectionEditStamp(_executionRequestVersion, _collectionEditWriteVersion);
            _storedInspectorUndos.Add(edit, new(target, slot, value!, stamp));
            return edit;
        });
    }

    public Task UndoCapturedInspectorNoteAsync(InspectorStoredEdit edit, CancellationToken cancellationToken = default) =>
        RunStoredInspectorWriteAsync(cancellationToken, () =>
        {
            if (!_storedInspectorUndos.TryGetValue(edit, out var undo) || !_storedInspectorUndos.Remove(edit) ||
                !Matches(undo.Target, undo.Slot, undo.Replacement, undo.Stamp))
                throw new InvalidOperationException(StoredNoteChanged);
            undo.Slot.Note.Value = undo.Slot.Original;
            _collectionEditWriteVersion++;
            return true;
        });

    private async Task<T> RunStoredInspectorWriteAsync<T>(CancellationToken token, Func<T> write)
    {
        token.ThrowIfCancellationRequested();
        if (!TryClaimCollectionEditGate())
            throw new InvalidOperationException("Finish the running operation before editing stored properties.");
        try
        {
            // Exact instance notes are plain storage. No adapter setter, getter, or PowerShell pipeline is invoked.
            return await Task.Run(() =>
            {
                lock (_pipelineSync)
                {
                    token.ThrowIfCancellationRequested();
                    return write();
                }
            }, token).ConfigureAwait(false);
        }
        finally { _executionGate.Release(); }
    }

    private bool Matches(object target, StoredInspectorSlot slot, object expected, CollectionEditStamp stamp) =>
        GetCollectionEditStamp() == stamp && IsCollectionRunspaceIdle() &&
        ReferenceEquals(ReadStoredInspectorNote(target, slot.Note.Name), slot.Note) && SameStoredInspectorScalar(expected, slot.Note.Value);

    private static PSNoteProperty? ReadStoredInspectorNote(object target, string name) =>
        PSObject.AsPSObject(target).Members["PSExtended"] is PSMemberSet extended &&
        extended.Members[name] is PSNoteProperty { IsSettable: true, IsInstance: true } note &&
        note.GetType() == typeof(PSNoteProperty) && note.Name == name ? note : null;

    private static bool SameStoredInspectorScalar(object expected, object? actual) =>
        expected.GetType().IsEnum ? expected.Equals(actual) : SameNestedScalar(expected, actual);

    private sealed record StoredInspectorSlot(PSNoteProperty Note, object Original, Type Type);
    private sealed record StoredInspectorAuthority(object Target, CollectionEditStamp Stamp,
        IReadOnlyDictionary<string, StoredInspectorSlot> Slots);
    private sealed record StoredInspectorUndo(object Target, StoredInspectorSlot Slot, object Replacement, CollectionEditStamp Stamp);
}
