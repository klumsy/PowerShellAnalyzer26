using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static class CallerLiteralSetup
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static string? ReadAssignedVariable(StatementAst statement, CancellationToken token)
    {
        if (statement is not AssignmentStatementAst { Operator: TokenKind.Equals,
                Left: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } target } assignment ||
            !WorkspaceModuleFolderLoad.IsOrdinaryLoaderVariable(target.VariablePath.UserPath) ||
            ReadExpression(assignment.Right) is not { } expression)
            return null;

        // These values are immaterial to the binding proof. Recognize their syntax without evaluating them.
        var remaining = 512;
        return IsLiteral(expression, 0) ? target.VariablePath.UserPath : null;

        bool IsLiteral(ExpressionAst value, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth >= 12 || --remaining < 0) return false;
            var next = depth + 1;
            return value switch
            {
                ConstantExpressionAst => true,
                VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true, VariablePath.UserPath: var name } =>
                    Names.Equals(name, "true") || Names.Equals(name, "false") || Names.Equals(name, "null"),
                ParenExpressionAst parenthesized => ReadExpression(parenthesized.Pipeline) is { } inner && IsLiteral(inner, next),
                HashtableAst table => IsLiteralTable(table, next),
                ArrayLiteralAst array => array.Elements.All(element => IsLiteral(element, next)),
                ArrayExpressionAst { SubExpression: { Traps: null or { Count: 0 } } body } => body.Statements.All(statement =>
                    ReadExpression(statement) is { } item && IsLiteral(item, next)),
                _ => false
            };
        }

        bool IsLiteralTable(HashtableAst table, int depth)
        {
            var keys = new HashSet<string>(Names);
            return table.KeyValuePairs.All(pair => pair.Item1 is StringConstantExpressionAst key && keys.Add(key.Value) &&
                ReadExpression(pair.Item2) is { } field && IsLiteral(field, depth));
        }
    }

    private static ExpressionAst? ReadExpression(StatementAst statement) => statement switch
    {
        CommandExpressionAst { Redirections.Count: 0 } expression => expression.Expression,
        PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } expression] } =>
            expression.Expression,
        _ => null
    };
}
