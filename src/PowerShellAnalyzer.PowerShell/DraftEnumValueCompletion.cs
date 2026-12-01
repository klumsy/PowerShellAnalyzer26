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
        if (source.Length > 32_768 || errors.Length > 1 || caret <= 0 || caret > source.Length ||
            source.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            !tokens.Any(static token => token.Kind == TokenKind.Enum))
        {
            return baseline;
        }

        cancellationToken.ThrowIfCancellationRequested();
        StringConstantExpressionAst? target = null;
        CommandParameterAst? emptyParameter = null;
        ExpressionAst? argument = null;
        CommandAst? command;
        var quote = '\0';
        var start = caret;
        var length = 0;
        var prefix = string.Empty;
        if (source[caret - 1] is ' ' or '\t' or ':' &&
            (caret == source.Length || source[caret] != '`') &&
            !tokens.Any(token => token.Kind == TokenKind.Comment && token.Extent.StartOffset == caret) &&
            baseline.All(item => item.ReplacementIndex == caret && item.ReplacementLength == 0 &&
                item.Kind is CompletionKind.ProviderItem or CompletionKind.ProviderContainer) &&
            DraftArgumentBinding.FindEmptyNamedArgument(source, caret, script, tokens, errors) is
                { Parent: CommandAst emptyCommand } parameterSlot)
        {
            emptyParameter = parameterSlot;
            command = emptyCommand;
        }
        else if (errors.Length == 0 && baseline.Length == 0 &&
            script.Find(node => node is StringConstantExpressionAst literal &&
                literal.Extent.StartOffset < caret && caret <= literal.Extent.EndOffset &&
                GetLiteralQuote(literal) is not null, searchNestedScriptBlocks: true) is StringConstantExpressionAst value &&
            GetLiteralQuote(value) is { } literalQuote)
        {
            target = value;
            quote = literalQuote;
            start = target.Extent.StartOffset;
            length = target.Extent.EndOffset - start;
            var quoteWidth = quote == '\0' ? 0 : 1;
            var prefixStart = start + quoteWidth;
            var prefixEnd = Math.Min(caret, target.Extent.EndOffset - quoteWidth);
            if (prefixEnd <= prefixStart)
            {
                return baseline;
            }

            prefix = source[prefixStart..prefixEnd];
            argument = target.Parent is ArrayLiteralAst array ? array : target;
            command = argument.Parent as CommandAst ?? (argument.Parent as CommandParameterAst)?.Parent as CommandAst;
        }
        else
        {
            return baseline;
        }

        if (command is not { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0 } ||
            command.CommandElements[0] is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Extent.Text != name.Value || !CommandSignatureContext.IsBareName(name.Value) ||
            EditorDraftScope.HasUncertainParameters(command) ||
            script.Find(node => node is CommandAst earlier && earlier.Extent.StartOffset < command.Extent.StartOffset &&
                (earlier.InvocationOperator == TokenKind.Dot || MayWriteDraftAlias(earlier, name.Value)),
                searchNestedScriptBlocks: true) is not null ||
            CommandSignatureContext.FindDraftFunction(script, command, name.Value, tokens, errors) is not { } function)
        {
            return baseline;
        }

        var declaredEnums = FindEnums(script, function, cancellationToken);
        if (declaredEnums.Count == 0 ||
            DraftFunctionSignature.Read(function, cancellationToken, DescribeDeclaredType) is not { } signature ||
            DraftArgumentBinding.FindBoundParameter(command, argument, emptyParameter, signature) is not { } parameter)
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

        var seen = baseline.Select(item => item.CompletionText).ToHashSet(Names);
        var draft = declaration.Members.Where(member => member.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Order(Names).Select(member => new CompletionItem(
                quote == '\0' ? member : $"{quote}{member}{quote}", member,
                $"Value of draft enum {declaration.Name}", start, length, CompletionKind.ParameterValue))
            .Where(item => seen.Add(item.CompletionText)).ToArray();
        return draft.Length == 0 ? baseline : [.. baseline, .. draft];

        string? DescribeDeclaredType(TypeName simpleName) =>
            simpleName.AssemblyName is null or "" && simpleName.Extent.Text == simpleName.Name &&
            declaredEnums.TryGetValue(simpleName.Name, out var found) ? found.Name : null;
    }

    private static bool MayWriteDraftAlias(CommandAst command, string target)
    {
        if (command.GetCommandName() is not { } qualified)
        {
            return false;
        }

        var spelling = qualified[(qualified.LastIndexOf('\\') + 1)..];
        if (Names.Equals(spelling, "Import-Alias") || Names.Equals(spelling, "ipal"))
        {
            return true;
        }
        if (!Names.Equals(spelling, "Set-Alias") && !Names.Equals(spelling, "New-Alias") &&
            !Names.Equals(spelling, "sal") && !Names.Equals(spelling, "nal"))
        {
            return false;
        }

        // An earlier alias may win over the draft function. A statically different Name
        // is safe; do not guess abbreviations, splats, or computed names.
        ExpressionAst? aliasName = null;
        var elements = command.CommandElements;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is VariableExpressionAst { Splatted: true })
            {
                return true;
            }
            if (elements[index] is not CommandParameterAst parameter ||
                !"Name".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (aliasName is not null || !Names.Equals(parameter.ParameterName, "Name"))
            {
                return true;
            }
            aliasName = parameter.Argument ?? (index + 1 < elements.Count ? elements[index + 1] as ExpressionAst : null);
            if (aliasName is null)
            {
                return true;
            }
        }

        aliasName ??= elements.Count > 1 ? elements[1] as StringConstantExpressionAst : null;
        return aliasName is not StringConstantExpressionAst literal || Names.Equals(literal.Value, target);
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
