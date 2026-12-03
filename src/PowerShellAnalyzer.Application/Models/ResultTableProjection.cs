using System.Collections.Immutable;

namespace PowerShellAnalyzer.Application.Models;

public sealed class ResultTableProjection
{
    private static readonly ImmutableDictionary<object, Occurrences> EmptyIndex =
        ImmutableDictionary.Create<object, Occurrences>(ReferenceEqualityComparer.Instance);
    private readonly ImmutableList<ResultTableRow> _rows;
    private readonly ImmutableDictionary<object, Occurrences> _positions;

    public ResultTableProjection(IReadOnlyList<string> columns, IReadOnlyList<ResultTableRow> rows)
        : this(columns.ToImmutableArray(), ImmutableList<ResultTableRow>.Empty, EmptyIndex)
    {
        (_rows, _positions) = CaptureAppend(rows);
    }

    private ResultTableProjection(IReadOnlyList<string> columns, ImmutableList<ResultTableRow> rows,
        ImmutableDictionary<object, Occurrences> positions)
    {
        Columns = columns;
        _rows = rows;
        _positions = positions;
    }

    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<ResultTableRow> Rows => _rows;

    internal ResultTableProjection Append(IReadOnlyList<string> columns, IReadOnlyList<ResultTableRow> rows)
    {
        if (rows.Count == 0) return this;
        var (appended, positions) = CaptureAppend(rows);
        return new(columns.ToImmutableArray(), appended, positions);
    }

    internal ResultTableProjection PatchOccurrences(IEnumerable<object> owners, Func<ResultTableRow, ResultTableRow> patch)
    {
        ImmutableList<ResultTableRow>.Builder? edited = null;
        foreach (var owner in owners)
        {
            if (!_positions.TryGetValue(owner, out var positions)) continue;
            Apply(positions.First);
            for (var more = positions.More; more is { IsEmpty: false }; more = more.Pop())
                Apply(more.Peek());
        }
        return edited is null ? this : new(Columns, edited.ToImmutable(), _positions);

        void Apply(int index)
        {
            var row = edited is null ? _rows[index] : edited[index];
            var replacement = patch(row);
            if (!ReferenceEquals(row, replacement)) (edited ??= _rows.ToBuilder())[index] = replacement;
        }
    }

    private (ImmutableList<ResultTableRow>, ImmutableDictionary<object, Occurrences>) CaptureAppend(
        IReadOnlyList<ResultTableRow> rows)
    {
        if (rows.Count == 0) return (_rows, _positions);
        var positions = _positions.ToBuilder();
        var index = _rows.Count;
        foreach (var row in rows)
        {
            // Cache row positions, not output IDs: only appends may change capture membership.
            if (row.Source is { } owner && row.CanPatchCapturedNotes)
                positions[owner] = positions.TryGetValue(owner, out var existing)
                    ? existing with { More = (existing.More ?? ImmutableStack<int>.Empty).Push(index) }
                    : new(index, null);
            index++;
        }
        return (_rows.AddRange(rows), positions.ToImmutable());
    }

    private readonly record struct Occurrences(int First, ImmutableStack<int>? More);
}
