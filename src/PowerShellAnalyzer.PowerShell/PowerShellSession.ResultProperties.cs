using System.Management.Automation;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private const string ResultPropertiesChanged = "The reviewed objects or their values changed. Reopen Properties for Selected Outputs.";
    private readonly ConditionalWeakTable<ResultPropertyReview, ResultPropertyLease> _resultPropertyLeases = new();

    public async Task<ResultPropertyReview?> OpenResultPropertyReviewAsync(IReadOnlyList<ResultTableRow> rows,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (rows.Count is < 2 or > ResultPropertyReview.MaximumOutputs || GetCollectionEditStamp() is not { } stamp) return null;
        var captured = rows.ToArray();
        // A passive inspection from the last selection may still be finishing.
        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(Open, cancellationToken).ConfigureAwait(false); }
        finally { _executionGate.Release(); }

        ResultPropertyReview? Open()
        {
            if (GetCollectionEditStamp() != stamp || !IsCollectionRunspaceIdle()) return null;
            var properties = new List<ResultSharedProperty>();
            var editable = new Dictionary<ResultSharedProperty, ResultPropertySlot[]>(ReferenceEqualityComparer.Instance);
            foreach (var column in captured[0].Cells.Keys.Order(StringComparer.OrdinalIgnoreCase).ThenBy(key => key, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ResultTableColumn.PropertyName(column) is not { Length: > 0 } name ||
                    !captured.All(row => row.Cells.ContainsKey(column))) continue;

                if (ReadSharedResultProperty(captured, name) is { } shared)
                {
                    properties.Add(shared.Property);
                    editable.Add(shared.Property, shared.Slots);
                }
                else
                {
                    var first = captured[0][column];
                    var mixed = captured.Any(row => row[column] != first);
                    properties.Add(new(name, mixed ? "Different captured displays" : first, "", mixed));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (GetCollectionEditStamp() != stamp) return null;
            var review = new ResultPropertyReview(captured.Length,
                captured.Select(row => row.Source).Distinct(ReferenceEqualityComparer.Instance).Count(), properties.AsReadOnly());
            _resultPropertyLeases.Add(review, new(stamp, editable));
            return review;
        }
    }

    private static (ResultSharedProperty Property, ResultPropertySlot[] Slots)? ReadSharedResultProperty(
        IReadOnlyList<ResultTableRow> rows, string name)
    {
        var slots = new Dictionary<object, ResultPropertySlot>(ReferenceEqualityComparer.Instance);
        Type? type = null;
        foreach (var row in rows)
        {
            if (row.Source is not { } owner || ReadCollectionNote(owner, name) is not { Value: { } value } note ||
                value is PSObject || (type is not null && value.GetType() != type) || GetStoredNoteLiteral(value) is not { } text ||
                !ResultTableProjectionService.MatchesCapturedScalar(row, name, value)) return null;
            type ??= value.GetType();
            if (slots.TryGetValue(owner, out var slot))
            {
                if (!ReferenceEquals(slot.Note, note) || !SameNestedScalar(slot.Original, value)) return null;
            }
            else slots.Add(owner, new(owner, note, value, text));
        }

        var first = slots.Values.First();
        var mixed = slots.Values.Any(slot => !SameNestedScalar(first.Original, slot.Original));
        return (new(name, mixed ? "Multiple values" : rows[0][ResultTableColumn.PropertyKey(name)], type!.Name, mixed,
            CanEdit: true, InitialText: mixed ? null : first.Text), slots.Values.ToArray());
    }

    public Task<ResultPropertyApplyResult> ApplyResultPropertyReviewAsync(ResultPropertyReview review, ResultSharedProperty property,
        string literal, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var retired = new ResultPropertyApplyResult([], ResultPropertiesChanged, IsRetired: true);
        if (!_resultPropertyLeases.TryGetValue(review, out var lease) || !lease.Slots.TryGetValue(property, out var slots))
            return Task.FromResult(retired);
        var type = slots[0].Original.GetType();
        if (!TryParseDebuggerScalar(literal, type, out var replacement) || replacement is null)
            return Task.FromResult(new ResultPropertyApplyResult([], $"Enter a valid {type.Name} literal. Expressions are not evaluated."));

        return RunResultPropertyOperationAsync(new ResultPropertyApplyResult([], "Finish the running operation before applying changes."),
            cancellationToken, Apply);

        ResultPropertyApplyResult Apply()
        {
            if (!IsCurrent()) return retired;
            var changes = new List<ResultSharedPropertyChange>();
            var writes = new HashSet<PSNoteProperty>(ReferenceEqualityComparer.Instance);
            foreach (var slot in slots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (SameNestedScalar(slot.Original, replacement)) continue;
                var before = _objectInspection.Inspect(slot.Owner, maxDepth: 0, cancellationToken: cancellationToken, evaluateDeferred: false);
                if (before.SummaryEntries.FirstOrDefault(entry => entry.Name == property.Name &&
                    entry is { IsDirectNote: true, IsError: false, RawValue: not null } &&
                    SameNestedScalar(slot.Original, entry.RawValue)) is not { } entry) return retired;
                var (confirmed, caption) = ObjectInspectionService.DescribeStoredScalarEdit(before, entry, replacement);
                changes.Add(new(slot.Owner, slot.Original, before, confirmed, caption));
                writes.Add(slot.Note);
            }

            // Recheck every target together before writing any of the exact stored note slots.
            lock (_pipelineSync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrent() || !_resultPropertyLeases.Remove(review)) return retired;
                foreach (var note in writes) note.Value = replacement;
                if (writes.Count > 0) _collectionEditWriteVersion++;
            }
            return new(changes.ToArray());
        }

        bool IsCurrent() => _resultPropertyLeases.TryGetValue(review, out var current) && ReferenceEquals(current, lease) &&
            GetCollectionEditStamp() == lease.Stamp && IsCollectionRunspaceIdle() && slots.All(slot =>
                ReferenceEquals(ReadCollectionNote(slot.Owner, property.Name), slot.Note) &&
                slot.Note.Value is { } value && value.GetType() == type && SameNestedScalar(slot.Original, value));
    }

    public void DiscardResultPropertyReview(ResultPropertyReview review)
    {
        lock (_pipelineSync) _resultPropertyLeases.Remove(review);
    }

    private async Task<T> RunResultPropertyOperationAsync<T>(T busy, CancellationToken token, Func<T> work)
    {
        if (!TryClaimCollectionEditGate()) return busy;
        try { return await Task.Run(work, token).ConfigureAwait(false); }
        finally { _executionGate.Release(); }
    }

    private sealed record ResultPropertyLease(CollectionEditStamp Stamp, IReadOnlyDictionary<ResultSharedProperty, ResultPropertySlot[]> Slots);
    private sealed record ResultPropertySlot(object Owner, PSNoteProperty Note, object Original, string Text);
}
