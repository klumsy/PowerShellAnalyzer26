using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class LiteralParameterValueCompletion
{
    private const int MaximumSourceChars = 32_768;
    private const int MaximumDefinitionChars = 131_072;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly char[] NeedsEscape = ['$', '"', '`'];

    public static void MarkVerifiedValues(string source, CompletionItem[] rows, Func<string, FunctionInfo?> findLiveFunction,
        CancellationToken cancellationToken)
    {
        if (source.Length > MaximumSourceChars || Array.Find(rows, HasApplicableSpan) is not { } first)
        {
            return;
        }

        var doubleQuoted = IsRawDoubleQuotedValue(first);
        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is not { } script ||
            errors.Length != 0 ||
            FindNamedArgument(script, source, first, doubleQuoted) is not { } target ||
            target.Command is not { InvocationOperator: TokenKind.Unknown } command ||
            command.CommandElements[0] is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Value != name.Extent.Text || !CommandSignatureContext.IsBareName(name.Value) ||
            EditorDraftScope.HasUncertainParameters(command) ||
            HasDraft(script, name.Value) || findLiveFunction(name.Value) is not { } live ||
            HasDraft(script, live.Name) || ReadLiteralValues(live.Definition, target.Parameter) is not { } values)
        {
            return;
        }

        // Apply an edit hint only to an SDK value that agrees with the literal
        // declaration. Keep the displayed rows, order, and spans unchanged.
        for (var i = 0; i < rows.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[i];
            if (row.ReplacementIndex != first.ReplacementIndex || row.ReplacementLength != first.ReplacementLength ||
                !(doubleQuoted ? IsRawDoubleQuotedValue(row) : IsRawEdgeWhitespaceValue(row)) || !values.Contains(row.ListItemText))
            {
                continue;
            }

            var insertion = doubleQuoted
                ? "\"" + row.ListItemText.Replace("`", "``", StringComparison.Ordinal)
                    .Replace("$", "`$", StringComparison.Ordinal).Replace("\"", "`\"", StringComparison.Ordinal) + "\""
                : "'" + row.ListItemText + "'";
            rows[i] = row with { VerifiedParameterValueInsertion = insertion };
        }

        bool HasApplicableSpan(CompletionItem row)
        {
            var start = row.ReplacementIndex;
            var length = row.ReplacementLength;
            if (start < 0 || length < 0 || start > source.Length - length)
            {
                return false;
            }

            if (length == 0)
            {
                return start > 0 && source[start - 1] is ' ' or '\t' &&
                    (start == source.Length || source[start] is ' ' or '\t' or '\r' or '\n') &&
                    IsRawEdgeWhitespaceValue(row);
            }

            var raw = source.AsSpan(start, length);
            return IsRawDoubleQuotedValue(row) && raw is ['"', .., '"'] ||
                IsRawEdgeWhitespaceValue(row) && CommandSignatureContext.IsBareName(raw);
        }
    }

    private static (CommandAst Command, string Parameter)? FindNamedArgument(ScriptBlockAst script, string source,
        CompletionItem candidate, bool doubleQuoted)
    {
        var start = candidate.ReplacementIndex;
        if (candidate.ReplacementLength == 0)
        {
            // The SDK can report a zero-width span before an existing value. The complete
            // command must end at the parameter; whitespace before the caret is not enough.
            var end = start;
            while (end > 0 && source[end - 1] is ' ' or '\t')
            {
                end--;
            }
            return script.Find(node => node is CommandAst { Redirections.Count: 0 } command && command.Extent.EndOffset == end &&
                command.CommandElements[^1] is CommandParameterAst { Argument: null } parameter && parameter.Extent.EndOffset == end &&
                parameter.Extent.Text == "-" + parameter.ParameterName, searchNestedScriptBlocks: true)
                is CommandAst matching ? (matching, ((CommandParameterAst)matching.CommandElements[^1]).ParameterName) : null;
        }

        var literalType = doubleQuoted ? StringConstantType.DoubleQuoted : StringConstantType.BareWord;
        return script.Find(node => node is StringConstantExpressionAst value && value.StringConstantType == literalType &&
            value.Extent.StartOffset == start && value.Extent.EndOffset == start + candidate.ReplacementLength &&
            (doubleQuoted || value.Extent.Text == value.Value), searchNestedScriptBlocks: true)
            is StringConstantExpressionAst argument ? GetNamedArgument(argument) : null;
    }

    private static bool IsRawDoubleQuotedValue(CompletionItem row) =>
        row.Kind == CompletionKind.ParameterValue && row.CompletionText is ['"', .., '"'] &&
        row.CompletionText.AsSpan(1, row.CompletionText.Length - 2).SequenceEqual(row.ListItemText) &&
        row.ToolTip == row.ListItemText && row.ListItemText.IndexOfAny(NeedsEscape) >= 0 &&
        row.ListItemText.All(char.IsAscii);

    private static bool IsRawEdgeWhitespaceValue(CompletionItem row)
    {
        if (row.Kind != CompletionKind.ParameterValue || row.CompletionText != row.ListItemText ||
            row.ToolTip != row.ListItemText)
        {
            return false;
        }

        // The SDK can emit a simple ValidateSet value with unquoted edge spaces.
        // Do not reinterpret arbitrary completion fragments as literal values.
        var word = row.ListItemText.AsSpan().Trim(" \t");
        return word.Length < row.ListItemText.Length && CommandSignatureContext.IsBareName(word);
    }

    private static (CommandAst Command, string Parameter)? GetNamedArgument(StringConstantExpressionAst value)
    {
        if (value.Parent is CommandParameterAst { Parent: CommandAst attached } parameter &&
            ReferenceEquals(parameter.Argument, value))
        {
            return (attached, parameter.ParameterName);
        }
        if (value.Parent is CommandAst command)
        {
            var index = command.CommandElements.IndexOf(value);
            if (index > 1 && command.CommandElements[index - 1] is CommandParameterAst { Argument: null } separate)
            {
                return (command, separate.ParameterName);
            }
        }
        return null;
    }

    private static bool HasDraft(ScriptBlockAst script, string name) =>
        script.Find(node => node is FunctionDefinitionAst definition &&
            Names.Equals(CommandSignatureContext.UnqualifiedName(definition), name), searchNestedScriptBlocks: true) is not null;

    private static HashSet<string>? ReadLiteralValues(string definition, string parameterName)
    {
        if (definition.Length > MaximumDefinitionChars ||
            PowerShellScriptParseService.ParseGuardedEditorSource(definition, out _, out var errors) is not
                { DynamicParamBlock: null, ParamBlock: { } block } || errors.Length != 0 ||
            block.Parameters.Where(parameter => Names.Equals(parameter.Name.VariablePath.UserPath, parameterName))
                .Take(2).ToArray() is not [var parameter] ||
            parameter.Attributes.OfType<AttributeAst>().ToArray() is not [var attribute] ||
            attribute.TypeName is not TypeName { AssemblyName: null or "" } type ||
            !(Names.Equals(type.Name, "ValidateSet") || Names.Equals(type.Name, "ValidateSetAttribute") ||
                Names.Equals(type.Name, typeof(ValidateSetAttribute).FullName)) ||
            attribute.NamedArguments.Count != 0 || attribute.PositionalArguments.Count == 0 ||
            !attribute.PositionalArguments.All(static value => value is StringConstantExpressionAst) ||
            type.GetReflectionAttributeType() != typeof(ValidateSetAttribute))
        {
            return null;
        }

        return attribute.PositionalArguments.Cast<StringConstantExpressionAst>()
            .Select(static value => value.Value).ToHashSet(StringComparer.Ordinal);
    }
}
