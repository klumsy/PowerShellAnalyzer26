using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal readonly record struct DraftMethodReceiver(ITypeName? DeclaredType, ExpressionAst? Initializer)
{
    internal static DraftMethodReceiver? Find(MemberExpressionAst call, ParseError[] errors)
    {
        return call.Static ? null : FindAt(call, call.Expression, errors);
    }

    internal static DraftMethodReceiver? FindAt(Ast use, ExpressionAst receiver, ParseError[] errors, bool allowTypeMember = false)
    {
        if (errors.Length > 64 || FindVariable(receiver) is not { } name || FindBody(use, allowTypeMember) is not { } body)
        {
            return null;
        }

        if (body.Index > 0)
        {
            // Only an adjacent direct statement dominates this use. Don't guess what an intervening command,
            // branch, callback or assignment might have done to the variable.
            var preceding = body.Block.Statements[body.Index - 1];
            if (preceding is not AssignmentStatementAst { Operator: TokenKind.Equals } assignment ||
                !IsComplete(preceding) ||
                preceding.Extent.EndOffset > body.Block.Statements[body.Index].Extent.StartOffset)
            {
                return null;
            }

            if (assignment.Left is ConvertExpressionAst { Child: VariableExpressionAst variable } typed &&
                SameVariable(variable))
            {
                return new(typed.Type.TypeName, null);
            }
            return assignment.Left is VariableExpressionAst local && SameVariable(local) &&
                assignment.Right is CommandExpressionAst { Redirections.Count: 0 } expression
                ? new(null, expression.Expression) : null;
        }

        // A typed parameter is useful before the first statement in an ordinary body, not inside a default.
        var parameters = body.Scope.ParamBlock?.Parameters ?? body.Function?.Parameters;
        var matches = parameters?.Where(parameter => SameVariable(parameter.Name)).Take(2).ToArray();
        return matches is [var match] && IsComplete(match) &&
            match.Attributes.OfType<TypeConstraintAst>().Take(2).ToArray() is [var constraint]
            ? new(constraint.TypeName, null) : null;

        bool SameVariable(VariableExpressionAst variable) => name.Equals(FindVariable(variable), StringComparison.OrdinalIgnoreCase);
        bool IsComplete(Ast node) => !errors.Any(error =>
            error.Extent.StartOffset < node.Extent.EndOffset && error.Extent.EndOffset > node.Extent.StartOffset);
    }

    private static string? FindVariable(ExpressionAst expression) => FindVariableReceiver(expression)?.VariablePath is { } path
        ? path.IsUnqualified ? path.UserPath : path.UserPath[(path.UserPath.IndexOf(':') + 1)..] : null;

    internal static VariableExpressionAst? FindVariableReceiver(ExpressionAst expression)
    {
        for (var depth = 0; depth < 8 && expression is ParenExpressionAst
            { Pipeline: PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } inner] } }; depth++)
        {
            expression = inner.Expression;
        }
        return expression is VariableExpressionAst { Splatted: false } variable &&
            (variable.VariablePath.IsUnqualified || variable.VariablePath.IsLocal) ? variable : null;
    }

    internal static (ScriptBlockAst Scope, NamedBlockAst Block, FunctionDefinitionAst? Function, int Index)? FindBody(
        Ast call, bool allowTypeMember = false)
    {
        Ast current = call;
        for (var depth = 0; depth < 16; depth++)
        {
            switch (current.Parent)
            {
                case NamedBlockAst { Unnamed: true, Traps: null or { Count: 0 }, Parent: ScriptBlockAst scope } block
                    when ReferenceEquals(scope.EndBlock, block) && current is StatementAst statement:
                    var index = block.Statements.IndexOf(statement);
                    if (index < 0)
                    {
                        return null;
                    }
                    return scope.Parent switch
                    {
                        null => (scope, block, null, index),
                        FunctionDefinitionAst { IsFilter: false, IsWorkflow: false, Parent: NamedBlockAst } function
                            when ReferenceEquals(function.Body, scope) => (scope, block, function, index),
                        FunctionDefinitionAst { Parent: FunctionMemberAst { Parent: TypeDefinitionAst } } method
                            when allowTypeMember && ReferenceEquals(method.Body, scope) => (scope, block, method, index),
                        _ => null
                    };
                case CommandExpressionAst { Redirections.Count: 0 }:
                case PipelineAst { PipelineElements: [var first, ..] } when ReferenceEquals(first, current):
                case ParenExpressionAst:
                case AssignmentStatementAst assignment when ReferenceEquals(assignment.Right, current) &&
                    assignment.Left is VariableExpressionAst:
                case ReturnStatementAst statement when allowTypeMember && ReferenceEquals(statement.Pipeline, current):
                    current = current.Parent;
                    break;
                // A sole expansion with a sole statement cannot run a sibling assignment or command
                // before reaching this receiver. More complex interpolation stays unproved.
                case StatementBlockAst { Traps: null or { Count: 0 }, Statements: [var only], Parent: SubExpressionAst expansion }
                    when ReferenceEquals(only, current) && ReferenceEquals(expansion.SubExpression, current.Parent):
                    current = expansion;
                    break;
                case ExpandableStringExpressionAst { NestedExpressions: [var nested] } text when ReferenceEquals(nested, current):
                    current = text;
                    break;
                default:
                    return null;
            }
        }
        return null;
    }
}
