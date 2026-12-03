using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DraftArgumentBinding
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CommandParameterAst? FindEmptyNamedArgument(string source, int caret, ScriptBlockAst script,
        Token[] tokens, ParseError[] errors)
    {
        // Inspect the complete command, not just text before the caret: an
        // argument or another parameter on the right makes this slot ambiguous.
        var end = caret;
        while (end > 0 && source[end - 1] is ' ' or '\t')
        {
            end--;
        }

        if (script.Find(node => node is CommandAst command && command.Extent.EndOffset == end &&
            command.CommandElements[^1] is CommandParameterAst { Argument: null } parameter &&
            parameter.Extent.EndOffset == end, searchNestedScriptBlocks: true)
            is not CommandAst matching)
        {
            return null;
        }

        var slot = (CommandParameterAst)matching.CommandElements[^1];
        var spelling = "-" + slot.ParameterName;
        if (slot.Extent.Text == spelling)
        {
            return end < caret && errors.Length == 0 ? slot : null;
        }

        // The only permitted parser recovery is the missing value on this exact colon.
        return slot.Extent.Text == spelling + ":" &&
            errors is [{ ErrorId: "ParameterRequiresArgument", IncompleteInput: false, Extent: var extent }] &&
            extent.StartOffset == end && extent.EndOffset == end &&
            tokens.Any(token => token is ParameterToken { UsedColon: true } &&
                token.Extent.StartOffset == slot.Extent.StartOffset && token.Extent.EndOffset == end)
            ? slot : null;
    }

    public static string? FindBoundParameter(CommandAst command, ExpressionAst? target, CommandParameterAst? emptyParameter,
        DraftFunctionSignature signature, bool allowNamedWithPositionals = false) =>
        FindBoundParameter(command, target, emptyParameter, signature.Sets.Select(set => set.Parameters).ToArray(),
            signature.Aliases, signature.IsSwitchParameter, signature.CanProvePositionalBindings, allowNamedWithPositionals);

    internal static string? FindBoundParameter(CommandAst command, ExpressionAst? target, CommandParameterAst? emptyParameter,
        IReadOnlyList<IReadOnlyList<CommandSignatureParameter>> sets,
        IReadOnlyDictionary<string, string[]> aliases, Func<string, bool> isSwitch, bool canProvePositions,
        bool allowNamedWithPositionals = false)
    {
        // PowerShell binds named arguments first, even those written after a
        // positional one. An alias must be declared and exact.
        var bound = new HashSet<string>(Names);
        var positional = new List<ExpressionAst>();
        var namedValuesAreLiteral = true;
        string? selected = null;
        var elements = command.CommandElements;
        for (var i = 1; i < elements.Count; i++)
        {
            if (elements[i] is not CommandParameterAst named)
            {
                if (elements[i] is not ExpressionAst expression)
                {
                    return null;
                }
                positional.Add(expression);
                continue;
            }

            if (aliases.FirstOrDefault(pair => Names.Equals(pair.Key, named.ParameterName) ||
                    pair.Value.Contains(named.ParameterName, Names)).Key is not { } canonical ||
                !bound.Add(canonical))
            {
                return null;
            }

            if (ReferenceEquals(named, emptyParameter))
            {
                if (isSwitch(canonical))
                {
                    return null;
                }
                selected = canonical;
                continue;
            }

            var spelling = "-" + named.ParameterName;
            if (named.Argument is null ? named.Extent.Text != spelling :
                !named.Extent.Text.StartsWith(spelling + ":", StringComparison.Ordinal))
            {
                return null;
            }

            var value = named.Argument;
            if (value is null && !isSwitch(canonical))
            {
                if (++i == elements.Count || elements[i] is not ExpressionAst expression)
                {
                    return null;
                }
                value = expression;
            }
            if (target is not null && ReferenceEquals(value, target))
            {
                selected = canonical;
            }
            namedValuesAreLiteral &= value is null || IsLiteralArgument(value);
        }

        var compatible = sets.Where(set => bound.All(name =>
            set.Any(parameter => Names.Equals(parameter.Name, name))));
        if (selected is not null && (positional.Count == 0 || !allowNamedWithPositionals))
        {
            return positional.Count == 0 && compatible.Any() ? selected : null;
        }

        var ordinal = positional.FindIndex(value => ReferenceEquals(value, target));
        if ((selected is null && ordinal < 0) || !canProvePositions || !namedValuesAreLiteral ||
            command.Parent is not PipelineAst pipeline || !ReferenceEquals(pipeline.PipelineElements[0], command) ||
            !positional.All(IsLiteralArgument))
        {
            return null;
        }

        (string Name, int? Position)[]? agreed = null;
        foreach (var set in compatible)
        {
            // Missing position numbers consume no arguments. Require every
            // name-compatible set to map the entire supplied sequence the same
            // way; never use defaults or value coercion to choose a set.
            var slots = set.Where(parameter => parameter.Position is not null && !bound.Contains(parameter.Name))
                .OrderBy(static parameter => parameter.Position).Take(positional.Count).ToArray();
            if (slots.Length != positional.Count || slots.Any(parameter => isSwitch(parameter.Name)))
            {
                return null;
            }

            var mapping = slots.Select(static parameter => (parameter.Name, parameter.Position)).ToArray();
            if (agreed is not null && !agreed.SequenceEqual(mapping))
            {
                return null;
            }
            agreed = mapping;
        }
        return agreed is null ? null : selected ?? agreed[ordinal].Name;
    }

    private static bool IsLiteralArgument(ExpressionAst expression) => expression is ArrayLiteralAst array
        ? array.Elements.All(IsScalarLiteral) : IsScalarLiteral(expression);

    private static bool IsScalarLiteral(ExpressionAst expression) =>
        expression is ConstantExpressionAst ||
        expression is VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } constant &&
        (Names.Equals(constant.VariablePath.UserPath, "true") || Names.Equals(constant.VariablePath.UserPath, "false") ||
            Names.Equals(constant.VariablePath.UserPath, "null"));
}
