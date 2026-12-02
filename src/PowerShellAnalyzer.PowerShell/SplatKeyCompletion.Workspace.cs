using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SplatKeyCompletion
{
    internal sealed record WorkspaceParameters(DraftFunctionSignature Signature, string Source, IDefinitionDiskWitness Witness);

    internal static bool MightCompleteWorkspaceSplat(string source, int caret) =>
        source.Length <= 32_768 && caret > 0 && caret < source.Length &&
        source.AsSpan(0, caret).Contains("@{", StringComparison.Ordinal) && source.AsSpan(caret).Contains('@');

    internal static CompletionItem[]? CompleteWorkspace(WorkspaceCompletionRequest request, string syntax,
        Func<WorkspaceCompletionRequest, int, WorkspaceParameters?> readParameters, CancellationToken token)
    {
        var caret = request.CaretOffset;
        token.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(syntax, out _, out var errors) is not { } script)
            return null;

        foreach (var table in script.FindAll(node => node is HashtableAst table &&
            table.Extent.StartOffset < caret && caret < table.Extent.EndOffset, true).Cast<HashtableAst>())
        {
            token.ThrowIfCancellationRequested();
            if (FindSplatTarget(table, allowWorkspaceScript: true) is not { } target ||
                table.Parent?.Parent is not AssignmentStatementAst { Left: VariableExpressionAst variable } assignment ||
                IsReserved(variable.VariablePath.UserPath) ||
                table.KeyValuePairs.Any(pair => pair.Item1 is not StringConstantExpressionAst name ||
                    !IsLiteralName(name) || !CommandSignatureContext.IsBareName(name.Value)))
                continue;

            var site = FindWorkspaceSite(syntax, caret, table, errors);
            if (site is null || table.KeyValuePairs.Any(pair => !IsWorkspaceLiteral(pair.Item2) &&
                    (pair.Item1 != site.Key || !IsRecoverableValue(syntax, table, pair.Item1, pair.Item2, errors))))
                continue;

            // The verified consumer is outside the replaced table. Blank the table only in the
            // proof parse, leaving offsets unchanged and never presenting this text to the SDK.
            var original = request.Caller.Text;
            var neutral = original.ToCharArray();
            for (var offset = table.Extent.StartOffset; offset < table.Extent.EndOffset; offset++)
                if (neutral[offset] is not ('\r' or '\n')) neutral[offset] = ' ';
            neutral[table.Extent.StartOffset] = '0';
            var proof = request with
            {
                Caller = request.Caller with { Text = new string(neutral) },
                CaretOffset = target.Command.CommandElements[0].Extent.StartOffset
            };
            if (readParameters(proof, assignment.Extent.StartOffset) is not { } parameters)
                return null;

            var sets = ReadDeclaredSets(parameters.Signature);
            var bound = new HashSet<string>(Names);
            foreach (var pair in table.KeyValuePairs.Where(pair => pair.Item1 != site.Key))
            {
                if (FindExactParameter(sets, ((StringConstantExpressionAst)pair.Item1).Value) is not { } canonical ||
                    !bound.Add(canonical.Name))
                    return [];
            }
            if (!TryReadNamedArguments(target, sets, out var explicitArguments))
                return [];
            bound.UnionWith(explicitArguments);
            sets = sets.Where(set => bound.All(name => set.Any(parameter => Names.Equals(parameter.Name, name)))).ToArray();

            if (site.IsKey)
                return sets.SelectMany(set => set).Where(parameter => !parameter.BindingOnly && !bound.Contains(parameter.Name) &&
                        parameter.Name.StartsWith(site.Prefix, StringComparison.OrdinalIgnoreCase) &&
                        CommandSignatureContext.IsBareName(parameter.Name))
                    .Select(parameter => parameter.Name).Distinct(Names).Order(Names)
                    .Select(name => Row(name, name, $"Splat parameter in {parameters.Source}", CompletionKind.ParameterName)).ToArray();

            if (FindExactParameter(sets, site.Key.Value) is not { } selected || bound.Contains(selected.Name))
                return [];
            if (!parameters.Signature.LiteralChoices.TryGetValue(selected.Name, out var choices))
                return null;
            return choices.Where(choice => choice.StartsWith(site.Prefix, StringComparison.OrdinalIgnoreCase)).Order(Names)
                .Select(choice => Row(DotSourcedLiteralValues.Quote(choice, site.Quote), choice,
                    $"Declared value for {selected.Name} in {parameters.Source}", CompletionKind.ParameterValue)).ToArray();

            CompletionItem Row(string text, string label, string detail, CompletionKind kind) =>
                new CompletionItem(text, label, detail, site.Start, site.Length, kind) { SourceDiskWitness = parameters.Witness };
        }
        return null;

        static bool IsReserved(string name) => new[] { "PSScriptRoot", "PSCommandPath", "PSDefaultParameterValues", "PSBoundParameters",
            "args", "input" }.Contains(name, Names);
    }

    private static WorkspaceSplatSite? FindWorkspaceSite(string source, int caret, HashtableAst table, ParseError[] errors)
    {
        foreach (var pair in table.KeyValuePairs)
        {
            var key = (StringConstantExpressionAst)pair.Item1;
            if (errors.Length != 0 && !IsRecoverableValue(source, table, key, pair.Item2, errors))
                continue;
            var width = key.StringConstantType == StringConstantType.BareWord ? 0 : 1;
            var start = key.Extent.StartOffset + width;
            var end = key.Extent.EndOffset - width;
            if (start < caret && caret <= end)
                return new(key, true, start, end - start, source[start..caret], '\0');

            if (pair.Item2 is PipelineAst { PipelineElements:
                    [CommandExpressionAst { Redirections.Count: 0, Expression: StringConstantExpressionAst value }] } &&
                value.StringConstantType is StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted && IsLiteralName(value) &&
                value.Extent.StartOffset < caret && caret < value.Extent.EndOffset)
            {
                start = value.Extent.StartOffset;
                end = value.Extent.EndOffset;
                return new(key, false, start, end - start, source[(start + 1)..caret], source[start]);
            }

            if (errors is [{ ErrorId: "MissingStatementInHashLiteral" }] && pair.Item2 is ErrorStatementAst missing &&
                caret >= missing.Extent.StartOffset && caret > key.Extent.EndOffset &&
                source.AsSpan(key.Extent.EndOffset, caret - key.Extent.EndOffset).Trim().SequenceEqual("="))
                return new(key, false, caret, 0, string.Empty, '\0');
        }
        return null;
    }

    private static bool IsWorkspaceLiteral(StatementAst statement) => IsSimpleValue(statement) ||
        statement is PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: ArrayLiteralAst array }] } &&
        array.Elements.All(IsScalarArgument);

    private sealed record WorkspaceSplatSite(StringConstantExpressionAst Key, bool IsKey, int Start, int Length, string Prefix, char Quote);
}
