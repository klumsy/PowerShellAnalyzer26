using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DotSourcedLiteralValues
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CompletionItem[] Append(WorkspaceCompletionRequest request, DotSourcedDefinitionResolver.CallSite site,
        CompletionItem[] baseline, Func<string, bool> hasLiveCommand, CancellationToken cancellationToken)
    {
        var name = site.Name.Value;
        if (EditorDraftScope.HasUncertainParameters(site.Command) || site.LocalNames.Contains(name) ||
            !site.CanReadLiteralValidateSet || FindValueSite(request, site) is not { } target ||
            baseline.Any(row => row.ReplacementIndex != target.Start || row.ReplacementLength != target.Length ||
                row.Kind is not (CompletionKind.ProviderItem or CompletionKind.ProviderContainer)) ||
            hasLiveCommand(name) ||
            DotSourcedDefinitionResolver.ReadGraph(site, request.OpenScripts, cancellationToken) is not { } graph ||
            graph.Find(name) is not { } declaration ||
            DraftFunctionSignature.Read(declaration.Definition, cancellationToken, allowLiteralValidateSet: true) is not { } signature ||
            DraftArgumentBinding.FindBoundParameter(site.Command, target.Argument, target.EmptyParameter, signature) is not { } parameter ||
            !signature.LiteralChoices.TryGetValue(parameter, out var choices) ||
            !IsSupportedArray(target, declaration.Definition, parameter, choices))
        {
            return baseline;
        }

        var seen = baseline.Select(row => row.CompletionText).ToHashSet(Names);
        var additions = choices.Where(choice => choice.StartsWith(target.Prefix, StringComparison.OrdinalIgnoreCase)).Order(Names)
            .Select(choice => new CompletionItem(Quote(choice, target.Quote), choice,
                $"Declared value of -{parameter} in {declaration.Source.RelativePath}",
                target.Start, target.Length, CompletionKind.ParameterValue))
            .Where(row => seen.Add(row.CompletionText)).ToArray();
        return additions.Length != 0 && graph.IsCurrent(cancellationToken) ? [.. baseline, .. additions] : baseline;
    }

    private static ValueSite? FindValueSite(WorkspaceCompletionRequest request, DotSourcedDefinitionResolver.CallSite site)
    {
        var text = request.Caller.Text;
        var caret = request.CaretOffset;
        if (caret == 0)
        {
            return null;
        }
        if (text[caret - 1] is ' ' or '\t' &&
            (caret == text.Length || text[caret] != '`') &&
            !site.Tokens.Any(token => token.Kind == TokenKind.Comment && token.Extent.StartOffset == caret) &&
            DraftArgumentBinding.FindEmptyNamedArgument(text, caret, site.Script, site.Tokens, []) is { } empty &&
            ReferenceEquals(empty.Parent, site.Command))
        {
            return new(caret, 0, string.Empty, '\0', null, null, empty);
        }

        if (site.Command.Find(node => node is StringConstantExpressionAst literal && literal.Extent.StartOffset < caret &&
                caret <= literal.Extent.EndOffset && LiteralQuote(literal) is not null,
                searchNestedScriptBlocks: false) is not StringConstantExpressionAst value ||
            ReferenceEquals(site.Name, value) || LiteralQuote(value) is not { } quote)
        {
            return null;
        }

        var argument = value.Parent is ArrayLiteralAst array ? array : (ExpressionAst)value;
        if (!ReferenceEquals(argument.Parent, site.Command) &&
            !(argument.Parent is CommandParameterAst named && ReferenceEquals(named.Argument, argument) &&
                ReferenceEquals(named.Parent, site.Command)))
        {
            return null;
        }

        var start = value.Extent.StartOffset;
        var end = value.Extent.EndOffset;
        var quoteWidth = quote == '\0' ? 0 : 1;
        return new(start, end - start, text[(start + quoteWidth)..Math.Min(caret, end - quoteWidth)], quote, value, argument, null);
    }

    private static bool IsSupportedArray(ValueSite target, FunctionDefinitionAst definition, string parameter, string[] choices)
    {
        if (target.Argument is not ArrayLiteralAst array)
        {
            return true;
        }

        var parameters = definition.Parameters ?? definition.Body.ParamBlock?.Parameters;
        return parameters?.Single(item => Names.Equals(item.Name.VariablePath.UserPath, parameter))
                .Attributes.OfType<TypeConstraintAst>().SingleOrDefault()?.TypeName is ArrayTypeName { Rank: 1 } &&
            array.Elements.All(item => ReferenceEquals(item, target.Value) ||
                item is StringConstantExpressionAst sibling && LiteralQuote(sibling) is not null &&
                choices.Contains(sibling.Value, Names));
    }

    private static char? LiteralQuote(StringConstantExpressionAst value)
    {
        var raw = value.Extent.Text.AsSpan();
        return value.StringConstantType switch
        {
            StringConstantType.BareWord when raw.SequenceEqual(value.Value) => '\0',
            StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted when raw.Length >= 2 &&
                raw[0] is '\'' or '"' && raw[0] == raw[^1] && raw[1..^1].SequenceEqual(value.Value) => raw[0],
            _ => null
        };
    }

    private static string Quote(string value, char quote)
    {
        if (quote == '"')
        {
            return "\"" + value.Replace("`", "``", StringComparison.Ordinal).Replace("$", "`$", StringComparison.Ordinal)
                .Replace("\"", "`\"", StringComparison.Ordinal) + "\"";
        }

        return quote == '\0' && char.IsAsciiLetter(value[0]) && CommandSignatureContext.IsBareName(value)
            ? value : "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private sealed record ValueSite(int Start, int Length, string Prefix, char Quote, StringConstantExpressionAst? Value,
        ExpressionAst? Argument, CommandParameterAst? EmptyParameter);
}
