using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DotSourcedLiteralValues
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CompletionItem[] Append(WorkspaceCompletionRequest request, DotSourcedDefinitionResolver.CallSite site,
        CompletionItem[] baseline, Func<string, bool> hasLiveCommand, CancellationToken cancellationToken,
        DotSourcedCompletion.LoaderContext? loaders)
    {
        var name = site.Name.Value;
        if (EditorDraftScope.HasUncertainParameters(site.Command) || site.LocalNames.Contains(name) ||
            !site.CanReadLiteralChoices ||
            FindValueSite(request.Caller.Text, request.CaretOffset, site.Script, site.Tokens, site.Command, site.Name, baseline) is not { } target ||
            hasLiveCommand(name) ||
            DotSourcedDefinitionResolver.ReadGraph(site, request.OpenScripts, cancellationToken) is not { } graph ||
            !DotSourcedCompletion.CanUse(graph, loaders) || graph.Find(name) is not { } declaration)
        {
            return baseline;
        }

        var additions = ProjectValues(site.Command, target, declaration.Definition, declaration.Source.RelativePath, baseline, cancellationToken);
        if (additions.Length == 0 || !graph.IsCurrent(cancellationToken)) return baseline;
        var witness = loaders?.Witness(graph, name) ?? DotSourcedDefinitionResolver.CreateWitness(graph);
        return [.. baseline, .. additions.Select(item => item with { SourceDiskWitness = witness })];
    }

    internal static CompletionItem[] ProjectValues(CommandAst command, ValueSite target, FunctionDefinitionAst declaration,
        string path, CompletionItem[] baseline, CancellationToken cancellationToken) =>
        DraftFunctionSignature.Read(declaration, cancellationToken, allowLiteralValidateSet: true, allowLiteralHints: true) is { } signature
            ? ProjectValues(command, target, signature, declaration.Parameters ?? declaration.Body.ParamBlock?.Parameters, path, baseline) : [];

    internal static CompletionItem[] ProjectValues(CommandAst command, ValueSite target, DraftFunctionSignature signature,
        IEnumerable<ParameterAst>? parameters, string path, CompletionItem[] baseline, bool allowNamedWithPositionals = false)
    {
        if (DraftArgumentBinding.FindBoundParameter(command, target.Argument, target.EmptyParameter, signature, allowNamedWithPositionals)
                is not { } parameter ||
            !signature.LiteralChoices.TryGetValue(parameter, out var choices) ||
            !IsSupportedArray(target, parameters, parameter, choices, allowOtherLiterals: signature.LiteralHintParameters.Contains(parameter)))
        {
            return [];
        }

        var description = signature.LiteralHintParameters.Contains(parameter) ? "Suggested" : "Declared";
        return ProjectRows(target, choices, $"{description} value of -{parameter} in {path}", baseline);
    }

    internal static CompletionItem[] ProjectRows(ValueSite target, string[] choices, string description, CompletionItem[] baseline)
    {
        var seen = baseline.Select(row => row.CompletionText).ToHashSet(Names);
        return choices.Where(choice => choice.StartsWith(target.Prefix, StringComparison.OrdinalIgnoreCase)).Order(Names)
            .Select(choice => new CompletionItem(Quote(choice, target.Quote), choice,
                description, target.Start, target.Length, CompletionKind.ParameterValue))
            .Where(row => seen.Add(row.CompletionText)).ToArray();
    }

    internal static ValueSite? FindValueSite(string text, int caret, ScriptBlockAst script, Token[] tokens, CommandAst command,
        CommandElementAst name, CompletionItem[] baseline) =>
        ReadValueSite(text, caret, script, tokens, command, name) is { } target &&
            baseline.All(row => row.ReplacementIndex == target.Start && row.ReplacementLength == target.Length &&
            row.Kind is CompletionKind.ProviderItem or CompletionKind.ProviderContainer) ? target : null;

    internal static ValueSite? ReadValueSite(string text, int caret, ScriptBlockAst script, Token[] tokens, CommandAst command,
        CommandElementAst name, ParseError[]? errors = null)
    {
        if (caret == 0)
        {
            return null;
        }
        if (text[caret - 1] is ' ' or '\t' or ':' &&
            (caret == text.Length || text[caret] != '`') &&
            !tokens.Any(token => token.Kind == TokenKind.Comment && token.Extent.StartOffset == caret) &&
            DraftArgumentBinding.FindEmptyNamedArgument(text, caret, script, tokens, errors ?? []) is { } empty &&
            ReferenceEquals(empty.Parent, command))
        {
            return new(caret, 0, string.Empty, '\0', null, null, empty);
        }

        return errors is not { Length: > 0 } && command.Find(node => node is StringConstantExpressionAst literal && literal.Extent.StartOffset < caret &&
                caret <= literal.Extent.EndOffset && LiteralQuote(literal) is not null,
                searchNestedScriptBlocks: false) is StringConstantExpressionAst value && !ReferenceEquals(name, value)
            ? ReadLiteralSite(text, caret, command, value) : null;
    }

    internal static ValueSite? ReadLiteralSite(string text, int caret, CommandAst command, StringConstantExpressionAst value)
    {
        if (ReferenceEquals(command.CommandElements[0], value) || LiteralQuote(value) is not { } quote)
        {
            return null;
        }

        var argument = value.Parent is ArrayLiteralAst array ? array : (ExpressionAst)value;
        if (!ReferenceEquals(argument.Parent, command) &&
            !(argument.Parent is CommandParameterAst named && ReferenceEquals(named.Argument, argument) &&
                ReferenceEquals(named.Parent, command)))
        {
            return null;
        }

        var start = value.Extent.StartOffset;
        var end = value.Extent.EndOffset;
        var quoteWidth = quote == '\0' ? 0 : 1;
        return new(start, end - start, text[(start + quoteWidth)..Math.Min(caret, end - quoteWidth)], quote, value, argument, null);
    }

    internal static bool IsSupportedArray(ValueSite target, IEnumerable<ParameterAst>? parameters, string parameter, string[] choices,
        bool allowOtherLiterals = false)
    {
        if (target.Argument is not ArrayLiteralAst)
        {
            return true;
        }

        return IsSupportedArray(target, parameters?.Single(item => Names.Equals(item.Name.VariablePath.UserPath, parameter))
            .Attributes.OfType<TypeConstraintAst>().SingleOrDefault()?.TypeName is ArrayTypeName { Rank: 1 }, choices, allowOtherLiterals);
    }

    internal static bool IsSupportedArray(ValueSite target, bool isVector, string[] choices, bool allowOtherLiterals = false) =>
        target.Argument is not ArrayLiteralAst array || isVector &&
        array.Elements.All(item => ReferenceEquals(item, target.Value) ||
                item is StringConstantExpressionAst sibling && LiteralQuote(sibling) is not null &&
                (allowOtherLiterals || choices.Contains(sibling.Value, Names)));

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

    internal static string Quote(string value, char quote)
    {
        if (quote == '"')
        {
            return "\"" + value.Replace("`", "``", StringComparison.Ordinal).Replace("$", "`$", StringComparison.Ordinal)
                .Replace("\"", "`\"", StringComparison.Ordinal) + "\"";
        }

        return quote == '\0' && char.IsAsciiLetter(value[0]) && CommandSignatureContext.IsBareName(value)
            ? value : "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    internal sealed record ValueSite(int Start, int Length, string Prefix, char Quote, StringConstantExpressionAst? Value,
        ExpressionAst? Argument, CommandParameterAst? EmptyParameter);
}
