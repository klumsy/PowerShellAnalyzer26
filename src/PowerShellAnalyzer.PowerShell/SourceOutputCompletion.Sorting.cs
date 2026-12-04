using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private static Shape.Record? ApplyIntegerSort(Shape.Record input, CommandAst command, CancellationToken token)
    {
        if (input.ExactRows is not { Count: > 0 and <= 128 } records ||
            ReadIntegerSort(command) is not { } sort)
            return null;

        var rows = new List<RankedRow>(records.Count);
        var keyWidths = new bool[sort.Properties.Length];
        foreach (var record in records)
        {
            token.ThrowIfCancellationRequested();
            if (record.IsDictionary) return null;
            var keys = new long[sort.Properties.Length];
            for (var i = 0; i < keys.Length; i++)
            {
                if (FindStoredField(record, sort.Properties[i])?.Value is not SourceRecordOutput.LiteralInteger integer) return null;
                if (rows.Count == 0) keyWidths[i] = integer.IsInt64;
                else if (keyWidths[i] != integer.IsInt64) return null;
                keys[i] = integer.Number;
            }
            rows.Add(new(record, keys, rows.Count));
        }

        rows.Sort((a, b) => CompareKeys(a, b) switch
        {
            0 => a.Ordinal.CompareTo(b.Ordinal),
            var order => order
        });
        // Without a stable sort, neither its implementation nor input order proves which tie comes first.
        if (!sort.Stable && sort.Top is null && sort.Bottom is null)
            for (var i = 1; i < rows.Count; i++)
                if (CompareKeys(rows[i - 1], rows[i]) == 0) return null;

        var selected = (sort.Top is { } top ? rows.Take(top) : sort.Bottom is { } bottom ? rows.TakeLast(bottom) : rows)
            .Select(row => row.Record).ToArray();
        return CommonFields(selected) is { } fields
            ? input with { Fields = fields, MaxRecords = selected.Length, ExactRows = selected }
            : null;

        int CompareKeys(RankedRow a, RankedRow b)
        {
            for (var i = 0; i < a.Keys.Length; i++)
            {
                var comparison = sort.Descending ? b.Keys[i].CompareTo(a.Keys[i]) : a.Keys[i].CompareTo(b.Keys[i]);
                if (comparison != 0) return comparison;
            }
            return 0;
        }
    }

    private static IntegerSort? ReadIntegerSort(CommandAst command)
    {
        ExpressionAst? property = null;
        int? top = null;
        int? bottom = null;
        var descending = false;
        var stable = false;
        var seen = new HashSet<string>(Names);
        var elements = command.CommandElements;
        if (elements.Count > 10) return null;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst parameter)
            {
                if (!seen.Add("Property") || elements[index] is not ExpressionAst positional) return null;
                property = positional;
                continue;
            }
            var name = parameter.ParameterName.ToUpperInvariant();
            if (!seen.Add(name)) return null;
            if (name is "DESCENDING" or "STABLE")
            {
                if (parameter.Argument is not null) return null;
                if (name == "DESCENDING") descending = true;
                else stable = true;
                continue;
            }
            if (name is not ("PROPERTY" or "TOP" or "BOTTOM")) return null;
            var argument = parameter.Argument ?? (++index < elements.Count ? elements[index] as ExpressionAst : null);
            if (name == "PROPERTY") property = argument;
            else if (argument is not ConstantExpressionAst { Value: int and > 0 and var count }) return null;
            else if (name == "TOP") top = count;
            else bottom = count;
        }
        if (stable && (top is not null || bottom is not null) || top is not null && bottom is not null ||
            property is null || Selectors(property) is not { Count: > 0 and <= 4 } selectors)
            return null;
        var keys = new HashSet<string>(Names);
        var properties = new List<string>(selectors.Count);
        foreach (var selector in selectors)
        {
            if (selector is not StringConstantExpressionAst literal || !SourceRecordOutput.IsStoredFieldName(literal.Value) ||
                WildcardPattern.ContainsWildcardCharacters(literal.Value) || literal.Value.Contains('`') || !keys.Add(literal.Value))
                return null;
            properties.Add(literal.Value);
        }
        return new(properties.ToArray(), descending, stable, top, bottom);
    }

    private sealed record IntegerSort(string[] Properties, bool Descending, bool Stable, int? Top, int? Bottom);
    private sealed record RankedRow(SourceRecordOutput.Fields Record, long[] Keys, int Ordinal);
}
