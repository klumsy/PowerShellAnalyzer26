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
        if (source.Length > MaximumSourceChars || Array.Find(rows, IsRawDoubleQuotedValue) is not { } first ||
            first.ReplacementIndex < 0 || first.ReplacementLength < 2 ||
            first.ReplacementIndex > source.Length - first.ReplacementLength ||
            source[first.ReplacementIndex] != '"' || source[first.ReplacementIndex + first.ReplacementLength - 1] != '"')
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is not { } script ||
            errors.Length != 0 ||
            script.Find(node => node is StringConstantExpressionAst { StringConstantType: StringConstantType.DoubleQuoted } &&
                node.Extent.StartOffset == first.ReplacementIndex &&
                node.Extent.EndOffset == first.ReplacementIndex + first.ReplacementLength, searchNestedScriptBlocks: true)
                is not StringConstantExpressionAst argument ||
            GetNamedArgument(argument) is not { } target ||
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
            if (row.ReplacementIndex == first.ReplacementIndex && row.ReplacementLength == first.ReplacementLength &&
                IsRawDoubleQuotedValue(row) && values.Contains(row.ListItemText))
            {
                var escaped = row.ListItemText.Replace("`", "``", StringComparison.Ordinal)
                    .Replace("$", "`$", StringComparison.Ordinal).Replace("\"", "`\"", StringComparison.Ordinal);
                rows[i] = row with { VerifiedParameterValueInsertion = "\"" + escaped + "\"" };
            }
        }
    }

    private static bool IsRawDoubleQuotedValue(CompletionItem row) =>
        row.Kind == CompletionKind.ParameterValue && row.CompletionText is ['"', .., '"'] &&
        row.CompletionText.AsSpan(1, row.CompletionText.Length - 2).SequenceEqual(row.ListItemText) &&
        row.ToolTip == row.ListItemText && row.ListItemText.IndexOfAny(NeedsEscape) >= 0 &&
        row.ListItemText.All(char.IsAscii);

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
