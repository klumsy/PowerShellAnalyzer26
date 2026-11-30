using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class QuotedSplatCompletion
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static CompletionItem[] CompleteIfMissing(string source, int caret, CompletionItem[] baseline,
        Func<string, Func<string, bool>, CommandInfo?> resolveLoaded, CancellationToken cancellationToken)
    {
        if (baseline.Length != 0 || source.Length > 32_768 || caret <= 0 || caret >= source.Length)
        {
            return baseline;
        }

        var start = caret;
        var end = caret;
        while (start > 0 && IsNameCharacter(source[start - 1]))
        {
            start--;
        }
        while (end < source.Length && IsNameCharacter(source[end]))
        {
            end++;
        }

        if (start == caret || start == 0 || end == source.Length ||
            source[start - 1] is not ('\'' or '"') || source[start - 1] != source[end] ||
            !source.AsSpan(0, start).Contains("@{", StringComparison.Ordinal) ||
            source.AsSpan(end + 1).TrimStart() is not ['=' or '}', ..])
        {
            return baseline;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is not { } script ||
            script.Find(node => node is StringConstantExpressionAst
                {
                    StringConstantType: StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted,
                    Parent: HashtableAst
                } literal &&
                literal.Extent.StartOffset == start - 1 && literal.Extent.EndOffset == end + 1 &&
                source.AsSpan(start, end - start).SequenceEqual(literal.Value), searchNestedScriptBlocks: true)
                is not StringConstantExpressionAst { Parent: HashtableAst table } key ||
            !CommandSignatureContext.IsBareName(key.Value) ||
            FindSplatTarget(table) is not { } invocation)
        {
            return baseline;
        }

        // Prove the key and decline tables with computed keys or values.
        var keyPair = table.KeyValuePairs.FirstOrDefault(pair => ReferenceEquals(pair.Item1, key));
        var missingValue = keyPair is not null && IsRecoverableValue(source, table, keyPair.Item1, keyPair.Item2, errors);
        if (keyPair is null || errors.Length != 0 && !missingValue ||
            table.KeyValuePairs.Any(pair => pair.Item1 is not StringConstantExpressionAst name ||
                !IsLiteralName(name) || !CommandSignatureContext.IsBareName(name.Value) ||
                !(IsSimpleValue(pair.Item2) || missingValue && ReferenceEquals(pair, keyPair))))
        {
            return baseline;
        }

        var otherKeys = table.KeyValuePairs.Where(pair => !ReferenceEquals(pair.Item1, key))
            .Select(pair => ((StringConstantExpressionAst)pair.Item1).Value).ToArray();
        var drafts = script.FindAll(static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: true)
            .Cast<FunctionDefinitionAst>().Select(CommandSignatureContext.UnqualifiedName).ToHashSet(Names);
        cancellationToken.ThrowIfCancellationRequested();
        if (resolveLoaded(invocation, name => drafts.Contains(name[(name.LastIndexOf('\\') + 1)..])) is not { } command)
        {
            return baseline;
        }

        var sets = ReadStaticSets(command, cancellationToken);
        var bound = new HashSet<string>(Names);
        foreach (var spelling in otherKeys)
        {
            var matches = sets.SelectMany(static set => set)
                .Where(parameter => Names.Equals(parameter.Name, spelling) || parameter.Aliases.Contains(spelling, Names))
                .Select(static parameter => parameter.Name).Distinct(Names).Take(2).ToArray();
            if (matches is not [var canonicalName] || !bound.Add(canonicalName))
            {
                return baseline;
            }
        }

        var prefix = source[start..caret];
        return sets.Where(set => bound.All(name => set.Any(parameter => Names.Equals(parameter.Name, name))))
            .SelectMany(static set => set).Select(static parameter => parameter.Name)
            .Where(name => !bound.Contains(name) && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                CommandSignatureContext.IsBareName(name))
            .Distinct(Names).Order(Names)
            .Select(name => new CompletionItem(name, name, $"Splat parameter for {command.Name}",
                start, end - start, CompletionKind.ParameterName)).ToArray();
    }

    private static string? FindSplatTarget(HashtableAst table)
    {
        if (table.Parent is not CommandExpressionAst { Parent: AssignmentStatementAst assignment } value ||
            !ReferenceEquals(assignment.Right, value) || assignment.Operator != TokenKind.Equals ||
            assignment.Left is not VariableExpressionAst { VariablePath.IsUnqualified: true } variable ||
            !CommandSignatureContext.IsBareName(variable.VariablePath.UserPath) ||
            assignment.Parent is not NamedBlockAst { Unnamed: true, Traps: null or { Count: 0 }, Parent: ScriptBlockAst scope } block ||
            !ReferenceEquals(scope.EndBlock, block) ||
            scope.Parent is not (null or FunctionDefinitionAst { IsFilter: false, IsWorkflow: false }))
        {
            return null;
        }

        var index = block.Statements.IndexOf(assignment);
        if (index < 0 || index + 1 >= block.Statements.Count ||
            block.Statements[index + 1] is not PipelineAst { PipelineElements: [CommandAst command, ..] } ||
            command.InvocationOperator is not (TokenKind.Unknown or TokenKind.Ampersand) ||
            command.Redirections.Count != 0 ||
            command.CommandElements is not [StringConstantExpressionAst name,
                VariableExpressionAst { Splatted: true, VariablePath.IsUnqualified: true } splat] ||
            !IsLiteralName(name) || !CommandSignatureContext.IsCommandName(name.Value) ||
            !Names.Equals(variable.VariablePath.UserPath, splat.VariablePath.UserPath))
        {
            return null;
        }

        // Only a single consumer, with no possible mutation or alternate use in
        // this body. Do not infer what an alias or function might do at runtime.
        return block.Find(node => node is VariableExpressionAst reference &&
                !ReferenceEquals(reference, variable) && !ReferenceEquals(reference, splat) &&
                Names.Equals(reference.VariablePath.UserPath[(reference.VariablePath.UserPath.LastIndexOf(':') + 1)..],
                    variable.VariablePath.UserPath), searchNestedScriptBlocks: true) is null
            ? name.Value : null;
    }

    private static bool IsLiteralName(StringConstantExpressionAst name) => name.StringConstantType switch
    {
        StringConstantType.BareWord => name.Extent.Text == name.Value,
        StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted =>
            name.Extent.Text is { Length: >= 2 } text && text[0] is '\'' or '"' &&
            text[0] == text[^1] && text.AsSpan(1, text.Length - 2).SequenceEqual(name.Value),
        _ => false
    };

    private static bool IsSimpleValue(StatementAst value) =>
        value is PipelineAst { PipelineElements: [CommandExpressionAst
        {
            Redirections.Count: 0,
            Expression: ConstantExpressionAst or VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true }
        }] };

    private static bool IsRecoverableValue(string source, HashtableAst table, ExpressionAst key, StatementAst value,
        ParseError[] errors)
    {
        // Only recover an unfinished final entry whose empty value the parser
        // identified. Later keys in a malformed table may be absent from its AST.
        if (errors is not [{ ErrorId: "MissingEqualsInHashLiteral" or "MissingStatementInHashLiteral" } error] ||
            value is not ErrorStatementAst)
        {
            return false;
        }

        var offset = error.Extent.StartOffset;
        if (offset != error.Extent.EndOffset || offset != value.Extent.StartOffset || offset != value.Extent.EndOffset ||
            offset < key.Extent.EndOffset || offset >= table.Extent.EndOffset ||
            !source.AsSpan(offset, table.Extent.EndOffset - offset).Trim().SequenceEqual("}"))
        {
            return false;
        }

        var intervening = source.AsSpan(key.Extent.EndOffset, offset - key.Extent.EndOffset).Trim();
        return error.ErrorId == "MissingEqualsInHashLiteral" ? intervening.IsEmpty : intervening.SequenceEqual("=");
    }

    private static Parameter[][] ReadStaticSets(CommandInfo command, CancellationToken cancellationToken)
    {
        if (command is CmdletInfo cmdlet && SignatureMetadataSafety.IsBuiltInCmdlet(cmdlet))
        {
            return cmdlet.ParameterSets.Select(set => set.Parameters.Where(static parameter => !parameter.IsDynamic)
                .Select(static parameter => new Parameter(parameter.Name, parameter.Aliases)).ToArray()).ToArray();
        }

        // For loaded functions read declaration source, not SDK binding metadata:
        // it cannot instantiate attributes or execute dynamicparam.
        if (command is FunctionInfo { Definition.Length: <= 32_768 } function &&
            PowerShellScriptParseService.ParseGuardedEditorSource(function.Definition, out _, out var errors) is { } body &&
            errors.Length == 0 && DraftFunctionSignature.Read(body, inlineParameters: null, cancellationToken) is { } signature)
        {
            return signature.Sets.Select(set => set.Parameters.Select(parameter =>
                new Parameter(parameter.Name, signature.Aliases[parameter.Name])).ToArray()).ToArray();
        }

        return [];
    }

    private static bool IsNameCharacter(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or '-';

    private sealed record Parameter(string Name, IReadOnlyList<string> Aliases);
}
