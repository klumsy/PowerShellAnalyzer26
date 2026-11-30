using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DraftEnumValueCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CompletionItem[] CompleteIfMissing(string source, int caret, CompletionItem[] baseline,
        ScriptBlockAst script, Token[] tokens, ParseError[] errors, Func<string, bool> hasLiveCommand,
        CancellationToken cancellationToken)
    {
        if (baseline.Length != 0 || source.Length > 32_768 || errors.Length != 0 || caret <= 0 || caret > source.Length ||
            source.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            !tokens.Any(static token => token.Kind == TokenKind.Enum))
        {
            return baseline;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (script.Find(node => node is StringConstantExpressionAst literal &&
                literal.Extent.StartOffset < caret && caret <= literal.Extent.EndOffset &&
                GetLiteralQuote(literal) is not null, searchNestedScriptBlocks: true)
                is not StringConstantExpressionAst target ||
            GetLiteralQuote(target) is not { } quote)
        {
            return baseline;
        }

        var start = target.Extent.StartOffset;
        var prefixStart = start + (quote == '\0' ? 0 : 1);
        var prefixEnd = Math.Min(caret, target.Extent.EndOffset - (quote == '\0' ? 0 : 1));
        if (prefixEnd <= prefixStart)
        {
            return baseline;
        }

        ExpressionAst argument = target.Parent is ArrayLiteralAst array ? array : target;
        var command = argument.Parent as CommandAst ?? (argument.Parent as CommandParameterAst)?.Parent as CommandAst;
        if (command is not { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0 } ||
            command.CommandElements[0] is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Extent.Text != name.Value || !CommandSignatureContext.IsBareName(name.Value) ||
            EditorDraftScope.HasUncertainParameters(command) ||
            script.Find(node => node is CommandAst { InvocationOperator: TokenKind.Dot } &&
                node.Extent.StartOffset < command.Extent.StartOffset, searchNestedScriptBlocks: true) is not null ||
            CommandSignatureContext.FindDraftFunction(script, command, name.Value, tokens, errors) is not { } function)
        {
            return baseline;
        }

        var declaredEnums = FindEnums(script, function, cancellationToken);
        if (declaredEnums.Count == 0 ||
            DraftFunctionSignature.Read(function, cancellationToken, DescribeDeclaredType) is not { } signature ||
            FindBoundParameter(command, argument, signature) is not { } parameter)
        {
            return baseline;
        }

        var parameters = function.Parameters ?? function.Body.ParamBlock?.Parameters;
        var type = parameters?.Single(param => Names.Equals(param.Name.VariablePath.UserPath, parameter))
            .Attributes.OfType<TypeConstraintAst>().SingleOrDefault()?.TypeName;
        var element = type is ArrayTypeName { Rank: 1, AssemblyName: null or "" } vector ? vector.ElementType : type;
        if (element is not TypeName simple || DescribeDeclaredType(simple) is not { } enumName ||
            !declaredEnums.TryGetValue(enumName, out var declaration) ||
            (argument is ArrayLiteralAst elements && (type is not ArrayTypeName ||
                elements.Elements.Any(item => !ReferenceEquals(item, target) &&
                    (item is not StringConstantExpressionAst other || GetLiteralQuote(other) is null ||
                        !declaration.Members.Contains(other.Value, Names))))) ||
            hasLiveCommand(name.Value))
        {
            return baseline;
        }

        var prefix = source[prefixStart..prefixEnd];
        return declaration.Members.Where(member => member.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Order(Names).Select(member => new CompletionItem(
                quote == '\0' ? member : $"{quote}{member}{quote}", member,
                $"Value of draft enum {declaration.Name}", start, target.Extent.EndOffset - start, CompletionKind.ParameterValue)).ToArray();

        string? DescribeDeclaredType(TypeName simpleName) =>
            simpleName.AssemblyName is null or "" && simpleName.Extent.Text == simpleName.Name &&
            declaredEnums.TryGetValue(simpleName.Name, out var found) ? found.Name : null;
    }

    private static Dictionary<string, DeclaredEnum> FindEnums(ScriptBlockAst script, FunctionDefinitionAst function,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, DeclaredEnum>(Names);
        var types = script.FindAll(static node => node is TypeDefinitionAst, searchNestedScriptBlocks: true)
            .Cast<TypeDefinitionAst>().ToArray();
        // These spellings would make static interpretation of the binding attributes uncertain.
        if (types.Any(static type => type.Name.ToUpperInvariant() is
            "ALIAS" or "ALIASATTRIBUTE" or "PARAMETER" or "PARAMETERATTRIBUTE" or "CMDLETBINDING" or "CMDLETBINDINGATTRIBUTE"))
        {
            return result;
        }

        foreach (var group in types.GroupBy(type => type.Name, Names))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Take(2).ToArray() is [var candidate] && candidate.IsEnum &&
                candidate.Attributes.Count == 0 && candidate.BaseTypes.Count == 0 && IsIdentifier(candidate.Name) &&
                ReferenceEquals(candidate.Parent, function.Parent) &&
                candidate.Extent.EndOffset <= function.Extent.StartOffset && ReadMembers(candidate) is { } members)
            {
                result.Add(candidate.Name, new(candidate.Name, members));
            }
        }
        return result;
    }

    private static string[]? ReadMembers(TypeDefinitionAst declaration)
    {
        var names = new HashSet<string>(Names);
        long next = 0;
        foreach (var member in declaration.Members)
        {
            if (member is not PropertyMemberAst { Attributes.Count: 0 } value ||
                !IsIdentifier(value.Name) || !names.Add(value.Name))
            {
                return null;
            }

            if (value.InitialValue is ConstantExpressionAst { Value: int number })
            {
                next = number;
            }
            else if (value.InitialValue is not null || next > int.MaxValue)
            {
                return null;
            }
            next++;
        }
        return names.ToArray();
    }

    private static string? FindBoundParameter(CommandAst command, ExpressionAst target, DraftFunctionSignature signature)
    {
        // Prove named binding without invoking PowerShell's binder (or inferring positions,
        // abbreviations, or argument types). An alias must be declared and exact.
        var bound = new HashSet<string>(Names);
        var parameters = signature.Sets.SelectMany(static set => set.Parameters)
            .DistinctBy(static param => param.Name, Names).ToDictionary(static param => param.Name, Names);
        string? selected = null;
        var elements = command.CommandElements;
        for (var i = 1; i < elements.Count; i++)
        {
            if (elements[i] is not CommandParameterAst named ||
                signature.Aliases.FirstOrDefault(pair => Names.Equals(pair.Key, named.ParameterName) ||
                    pair.Value.Contains(named.ParameterName, Names)).Key is not { } canonical ||
                !bound.Add(canonical))
            {
                return null;
            }

            var spelling = "-" + named.ParameterName;
            if (named.Argument is null ? named.Extent.Text != spelling :
                !named.Extent.Text.StartsWith(spelling + ":", StringComparison.Ordinal))
            {
                return null;
            }

            var value = named.Argument;
            if (value is null && parameters[canonical].TypeName != nameof(SwitchParameter))
            {
                if (++i == elements.Count || elements[i] is not ExpressionAst expression)
                {
                    return null;
                }
                value = expression;
            }
            if (ReferenceEquals(value, target))
            {
                selected = canonical;
            }
        }

        return selected is not null && signature.Sets.Any(set => bound.All(name =>
            set.Parameters.Any(parameter => Names.Equals(parameter.Name, name)))) ? selected : null;
    }

    private static char? GetLiteralQuote(StringConstantExpressionAst literal)
    {
        if (!IsIdentifier(literal.Value))
        {
            return null;
        }

        var raw = literal.Extent.Text.AsSpan();
        return literal.StringConstantType switch
        {
            StringConstantType.BareWord when raw.SequenceEqual(literal.Value) => '\0',
            StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted when raw.Length >= 2 &&
                raw[0] is '\'' or '"' && raw[0] == raw[^1] && raw[1..^1].SequenceEqual(literal.Value) => raw[0],
            _ => null
        };
    }

    private static bool IsIdentifier(string name) => name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') &&
        name.All(static ch => char.IsLetterOrDigit(ch) || ch == '_');

    private sealed record DeclaredEnum(string Name, string[] Members);
}
