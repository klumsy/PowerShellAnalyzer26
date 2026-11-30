using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static class AutomaticWatchExpression
{
    public static string? GetAllowedExpression(string text)
    {
        var script = Parser.ParseInput(text, out _, out var errors);
        if (errors.Length != 0 || script.EndBlock is not { Unnamed: true, Statements: [var statement] } ||
            script.EndBlock.Traps is { Count: > 0 } ||
            script.BeginBlock is not null || script.ProcessBlock is not null || script.CleanBlock is not null ||
            script.DynamicParamBlock is not null || script.ParamBlock is not null ||
            script.UsingStatements.Count != 0 || script.ScriptRequirements is not null ||
            GetSingleExpression(statement) is not { } expression)
        {
            return null;
        }

        // This is a syntax restriction, not a purity guarantee. A member read can run a getter.
        var current = expression;
        while (true)
        {
            switch (current)
            {
                case ConstantExpressionAst:
                case VariableExpressionAst { Splatted: false, VariablePath.IsVariable: true }:
                    return expression.Extent.Text;
                case MemberExpressionAst { Static: false, Member: StringConstantExpressionAst } member
                    when member.GetType() == typeof(MemberExpressionAst):
                    current = member.Expression;
                    break;
                case ParenExpressionAst paren when GetSingleExpression(paren.Pipeline) is { } inner:
                    current = inner;
                    break;
                default:
                    return null;
            }
        }
    }

    private static ExpressionAst? GetSingleExpression(StatementAst statement) =>
        statement is PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } command] }
            ? command.Expression
            : null;
}
