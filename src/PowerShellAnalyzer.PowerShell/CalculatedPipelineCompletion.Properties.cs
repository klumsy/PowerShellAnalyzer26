using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class CalculatedPipelineCompletion
{
    private static readonly PropertyProfile SortProperties =
        new("Descending Stable Unique CaseSensitive", "Top Bottom", "Ascending Descending");
    private static readonly IReadOnlyDictionary<Type, PropertyProfile> PropertyProfiles = new Dictionary<Type, PropertyProfile>
    {
        [typeof(SortObjectCommand)] = SortProperties,
        [typeof(GroupObjectCommand)] = new("NoElement AsHashTable AsString CaseSensitive", "", ""),
        [typeof(MeasureObjectCommand)] = new("Sum Minimum Maximum Average StandardDeviation AllStats", "", null),
        [typeof(SelectObjectCommand)] = new("Unique Wait CaseInsensitive", "First Last Skip SkipLast", "Name Label"),
        [typeof(FormatTableCommand)] = new("AutoSize Wrap HideTableHeaders", "", "Name Label FormatString Width Alignment", IsFormat: true),
        [typeof(FormatListCommand)] = new("", "", "Name Label FormatString", IsFormat: true),
        [typeof(FormatWideCommand)] = new("AutoSize", "Column", "FormatString", IsFormat: true, SingleProperty: true),
        [typeof(FormatCustomCommand)] = new("", "Depth", "Depth", IsFormat: true),
        [typeof(ConvertToHtmlCommand)] = new("Fragment", "As Body Head Title PreContent PostContent CssUri", "Name Label Width Alignment")
    };

    private static Consumer? FindCalculatedPropertyUse(ExpressionAst expression, bool isMember)
    {
        ExpressionAst selector = expression;
        if (expression.Parent is CommandExpressionAst { Parent: PipelineAst { Parent: HashtableAst table } })
            selector = table;
        if (selector.Parent is ArrayLiteralAst list) selector = list;
        var command = selector.Parent switch
        {
            CommandAst direct => direct,
            CommandParameterAst { Parent: CommandAst named } => named,
            _ => null
        };
        // The exact bound argument and table key are checked only after identifying the stock consumer.
        return command is null ? null : new(command, null, isMember, SelectorExpression: expression, IsSelectorOnly: true);
    }

    private static bool SupportsCalculatedProperty(Type type, Consumer use) =>
        (use.SelectorExpression is not null || use.EmptySelector is not null) &&
        PropertyProfiles.TryGetValue(type, out var profile) &&
        TryReadPropertySelectors(use.Command, profile, use.SelectorExpression, use.EmptySelector);

    private static bool TryReadPropertySelectors(CommandAst command, PropertyProfile profile, ExpressionAst? target,
        CommandParameterAst? emptySelector = null)
    {
        if (command.CommandElements.Count > 48 || HasExplicitInput(command)) return false;
        var seen = new HashSet<string>(Names);
        var found = false;
        for (var i = 1; i < command.CommandElements.Count; i++)
        {
            var element = command.CommandElements[i];
            var name = "Property";
            ExpressionAst? value = element as ExpressionAst;
            if (element is CommandParameterAst parameter)
            {
                name = parameter.ParameterName;
                if (ReferenceEquals(parameter, emptySelector))
                {
                    if (!seen.Add(name) || i != command.CommandElements.Count - 1 ||
                        (!Names.Equals(name, "Property") && (!profile.IsFormat || !Names.Equals(name, "GroupBy")))) return false;
                    found = true;
                    continue;
                }
                if (HasWord(profile.Switches, name))
                {
                    if (!seen.Add(name) || parameter.Argument is not null) return false;
                    continue;
                }
                value = parameter.Argument ?? (++i < command.CommandElements.Count
                    ? command.CommandElements[i] as ExpressionAst : null);
            }
            if (value is null || !seen.Add(name)) return false;

            var grouping = Names.Equals(name, "GroupBy") && profile.IsFormat;
            if (Names.Equals(name, "Property") || grouping)
            {
                var keys = grouping ? "Name Label FormatString" : profile.TableKeys;
                if (value is ArrayLiteralAst list)
                {
                    if (grouping || profile.SingleProperty || list.Elements.Count > 32) return false;
                    foreach (var item in list.Elements)
                        if (!ReadSelector(item, keys, target, ref found)) return false;
                }
                else if (!ReadSelector(value, keys, target, ref found)) return false;
            }
            else if (!HasWord(profile.Options, name) || !IsLiteralDisplayOption(value))
            {
                return false;
            }
        }

        return target is null && emptySelector is null ? seen.Contains("Property") : found;
    }

    private static bool ReadSelector(ExpressionAst selector, string? keys, ExpressionAst? target, ref bool found)
    {
        if (selector is StringConstantExpressionAst ||
            selector is ScriptBlockExpressionAst && IsPassiveStageArgument(selector))
        {
            found |= ReferenceEquals(selector, target);
            return true;
        }

        if (keys is null || selector is not HashtableAst { KeyValuePairs.Count: > 0 and <= 6 } table) return false;
        var seen = new HashSet<string>(Names);
        foreach (var (key, value) in table.KeyValuePairs)
        {
            if (key is not StringConstantExpressionAst literal ||
                value is not PipelineAst { Background: false, PipelineElements:
                    [CommandExpressionAst { Redirections.Count: 0, Expression: var expression }] })
                return false;
            var name = literal.Value.ToUpperInvariant() switch
            {
                "E" => "Expression",
                "N" => "Name",
                "L" => "Label",
                _ => literal.Value
            };
            if (!seen.Add(Names.Equals(name, "Label") ? "Name" : name)) return false;
            if (Names.Equals(name, "Expression"))
            {
                if (expression is not (StringConstantExpressionAst or ScriptBlockExpressionAst) ||
                    !IsPassiveStageArgument(expression)) return false;
                found |= ReferenceEquals(expression, target);
            }
            else if (!HasWord(keys, name) || !IsLiteralDisplayOption(expression)) return false;
        }
        return seen.Contains("Expression");
    }

    private static bool IsLiteralDisplayOption(ExpressionAst expression) => expression switch
    {
        ConstantExpressionAst => true,
        VariableExpressionAst value => IsPassiveExpression(value, 0),
        ArrayLiteralAst { Elements.Count: <= 16 } list => list.Elements.All(value => value is ConstantExpressionAst),
        _ => false
    };

    private static bool HasWord(string words, string name) =>
        words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(name, Names);

    private sealed record PropertyProfile(string Switches, string Options, string? TableKeys,
        bool IsFormat = false, bool SingleProperty = false);
}
