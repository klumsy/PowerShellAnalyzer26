using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private static Shape.Record? TryGroupStage(Type command, CommandAst stage, Shape.Record input, bool singleRow)
    {
        if (command != typeof(GroupObjectCommand) || CalculatedPipelineCompletion.HasExplicitInput(stage))
            return null;
        ExpressionAst? properties = null;
        var seen = new HashSet<string>(Names);
        var noElement = false;
        var args = stage.CommandElements;
        for (var index = 1; index < args.Count; index++)
        {
            if (args[index] is not CommandParameterAst parameter)
            {
                if (properties is not null || args[index] is not ExpressionAst positional) return null;
                properties = positional;
                continue;
            }

            if (!seen.Add(parameter.ParameterName)) return null;
            switch (parameter.ParameterName.ToUpperInvariant())
            {
                case "NOELEMENT" when parameter.Argument is null:
                    noElement = true;
                    break;
                case "CASESENSITIVE" when parameter.Argument is null:
                    break;
                case "PROPERTY" when properties is null:
                    properties = parameter.Argument ?? (++index < args.Count ? args[index] as ExpressionAst : null);
                    if (properties is null) return null;
                    break;
                default:
                    // Hashtable mode, callbacks, splats, explicit inputs and abbreviated flags are not proven.
                    return null;
            }
        }

        bool IsKnownKey(ExpressionAst key) => key is StringConstantExpressionAst literal &&
            !WildcardPattern.ContainsWildcardCharacters(literal.Value) && input.Fields.Members.ContainsKey(literal.Value);
        if (properties is not null && !IsKnownKey(properties) &&
            (properties is not ArrayLiteralAst { Elements.Count: > 0 and <= 16 } keys || !keys.Elements.All(IsKnownKey)))
            return null;
        var bound = singleRow ? Math.Min(1, input.MaxRecords) : input.MaxRecords;
        return new(new(new Dictionary<string, SourceRecordOutput.Value>(Names)
        {
            ["Count"] = SourceRecordOutput.Unknown,
            ["Name"] = SourceRecordOutput.Unknown,
            ["Values"] = SourceRecordOutput.Unknown,
            ["Group"] = noElement ? new SourceRecordOutput.Items([]) : new SourceRecordOutput.GroupMembers(input.Fields, bound)
        }), bound);
    }

    private static Shape.Record? TryExpandGroupStage(Type command, CommandAst stage, Shape.Record input)
    {
        if (command != typeof(SelectObjectCommand)) return null;
        var parameter = stage.CommandElements switch
        {
            [_, CommandParameterAst { Argument: StringConstantExpressionAst } attached] => attached,
            [_, CommandParameterAst { Argument: null } separate, StringConstantExpressionAst] => separate,
            _ => null
        };
        var property = (parameter?.Argument ?? stage.CommandElements[^1]) as StringConstantExpressionAst;
        return parameter is not null && Names.Equals(parameter.ParameterName, "ExpandProperty") && property is not null &&
            input.Fields.Members.GetValueOrDefault(property.Value) is SourceRecordOutput.GroupMembers group
            ? new(group.Element, group.MaxRecords)
            : null;
    }
}
