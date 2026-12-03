using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private static Shape? TryGroupStage(Type command, CommandAst stage, Shape.Record input)
    {
        if (command != typeof(GroupObjectCommand) || CalculatedPipelineCompletion.HasExplicitInput(stage))
            return null;
        ExpressionAst? properties = null;
        var seen = new HashSet<string>(Names);
        var noElement = false;
        var caseSensitive = false;
        var asString = false;
        var asHashtable = false;
        var args = stage.CommandElements;
        for (var index = 1; index < args.Count; index++)
        {
            if (args[index] is not CommandParameterAst parameter)
            {
                if (properties is not null || args[index] is not ExpressionAst positional) return null;
                properties = positional;
                continue;
            }

            var name = parameter.ParameterName.ToUpperInvariant();
            if (!seen.Add(name == "AHT" ? "ASHASHTABLE" : name)) return null;
            switch (name)
            {
                case "NOELEMENT" when parameter.Argument is null:
                    noElement = true;
                    break;
                case "CASESENSITIVE" when parameter.Argument is null:
                    caseSensitive = true;
                    break;
                case "ASHASHTABLE" or "AHT" when parameter.Argument is null:
                    asHashtable = true;
                    break;
                case "ASSTRING" when parameter.Argument is null:
                    asString = true;
                    break;
                case "PROPERTY" when properties is null:
                    properties = parameter.Argument ?? (++index < args.Count ? args[index] as ExpressionAst : null);
                    if (properties is null) return null;
                    break;
                default:
                    // Callbacks, splats, explicit inputs and abbreviated flags are not proven.
                    return null;
            }
        }

        bool IsKnownKey(ExpressionAst key) => key is StringConstantExpressionAst literal &&
            !WildcardPattern.ContainsWildcardCharacters(literal.Value) && input.Fields.Members.ContainsKey(literal.Value);
        if (asHashtable)
            return properties is StringConstantExpressionAst key && IsKnownKey(key) && input.ExactRows is { } rows
                ? BuildGroupLookup(rows, key.Value, caseSensitive, noElement)
                : null;
        if (asString) return null;
        if (properties is not null && !IsKnownKey(properties) &&
            (properties is not ArrayLiteralAst { Elements.Count: > 0 and <= 16 } keys || !keys.Elements.All(IsKnownKey)))
            return null;
        var bound = input.MaxRecords;
        return new Shape.Record(new(new Dictionary<string, SourceRecordOutput.Value>(Names)
        {
            ["Count"] = SourceRecordOutput.Unknown,
            ["Name"] = SourceRecordOutput.Unknown,
            ["Values"] = SourceRecordOutput.Unknown,
            ["Group"] = noElement ? new SourceRecordOutput.Items([]) : new SourceRecordOutput.GroupMembers(input.Fields, bound)
        }), bound);
    }

    private static Shape.GroupLookup? BuildGroupLookup(IReadOnlyList<SourceRecordOutput.Fields> rows, string property,
        bool caseSensitive, bool noElement)
    {
        var groups = new Dictionary<string, List<SourceRecordOutput.Value>>(StringComparer.Ordinal);
        // The cmdlet groups and indexes using culture-aware comparisons. Do not
        // infer membership for distinct spellings that could be folded together.
        var culture = new HashSet<string>(caseSensitive ? StringComparer.CurrentCulture : StringComparer.CurrentCultureIgnoreCase);
        var invariant = new HashSet<string>(caseSensitive ? StringComparer.InvariantCulture : StringComparer.InvariantCultureIgnoreCase);
        foreach (var row in rows)
        {
            if (row.Members.GetValueOrDefault(property) is not SourceRecordOutput.LiteralText { Text: var key } ||
                !SourceRecordOutput.IsStoredFieldName(key)) return null;
            if (!groups.TryGetValue(key, out var members))
            {
                if (!culture.Add(key) || !invariant.Add(key)) return null;
                groups.Add(key, members = []);
            }
            if (!noElement) members.Add(row);
        }
        return groups.Count == 0 ? null : new(new(groups.ToDictionary(group => group.Key,
            group => (SourceRecordOutput.Value)new SourceRecordOutput.Items(group.Value), StringComparer.Ordinal),
            IsDictionary: true, CaseSensitive: true));
    }
}
