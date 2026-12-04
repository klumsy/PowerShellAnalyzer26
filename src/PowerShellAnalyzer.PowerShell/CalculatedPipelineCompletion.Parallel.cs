using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class CalculatedPipelineCompletion
{
    private static Consumer? FindParallelItemUse(ExpressionAst access)
    {
        Ast child = access;
        for (var parent = access.Parent; parent is not null && parent is not ScriptBlockAst; child = parent, parent = parent.Parent)
        {
            if (parent is not NamedBlockAst
                {
                    Unnamed: true, Traps: null or { Count: 0 }, Statements.Count: > 0 and <= 64,
                    Parent: ScriptBlockAst
                    {
                        ParamBlock: null, BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null, CleanBlock: null,
                        UsingStatements.Count: 0, Attributes.Count: 0, Parent: ScriptBlockExpressionAst argument
                    } block
                } body || !ReferenceEquals(block.EndBlock, body) || child is not StatementAst statement)
                continue;

            var command = argument.Parent switch
            {
                CommandAst direct => direct,
                CommandParameterAst { Parent: CommandAst attached } => attached,
                _ => null
            };
            if (command is null || ReadParallelCallback(command) is not { } parallel ||
                !ReferenceEquals(parallel.Body, argument)) return null;

            for (var i = 0; i < body.Statements.Count; i++)
            {
                var item = body.Statements[i];
                if (ReferenceEquals(item, statement))
                {
                    var expression = ReadValue(LocalAssignment(item) ?? item);
                    var passive = expression is not null && IsPassiveExpression(expression, 0);
                    return passive || IsLeadingRead(access, statement)
                        ? new(command, "Parallel", IsMember: true)
                        : null;
                }

                // Only a literal initialization of an ordinary worker-local variable can precede the access.
                if (LocalAssignment(item) is not { } value || ReadValue(value) is not { } literal ||
                    !SourceRecordOutput.IsInertLiteral(literal)) return null;
            }
        }
        return null;

        static StatementAst? LocalAssignment(StatementAst statement) => statement is AssignmentStatementAst
        {
            Operator: TokenKind.Equals, Left: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } local,
            Right: var value
        } && !IsPipelineItem(local) && IsIdentifier(local.VariablePath.UserPath) ? value : null;

        static ExpressionAst? ReadValue(StatementAst statement) => statement switch
        {
            CommandExpressionAst { Redirections.Count: 0, Expression: var expression } => expression,
            PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var expression }] }
                => expression,
            _ => null
        };

        static bool IsLeadingRead(Ast access, StatementAst statement)
        {
            for (var node = access; !ReferenceEquals(node, statement); node = node.Parent)
                if (node.Parent is not { } next || !SourceOutputCompletion.IsLeadingRead(next, node)) return false;
            return true;
        }
    }

    private static (ScriptBlockExpressionAst Body, bool IsJob)? ReadParallelCallback(CommandAst command)
    {
        if (command.InvocationOperator != TokenKind.Unknown || command.Redirections.Count != 0) return null;
        var elements = command.CommandElements;
        ScriptBlockExpressionAst? body = null;
        var options = new HashSet<string>(Names);
        for (var i = 1; i < elements.Count; i++)
        {
            if (elements[i] is not CommandParameterAst option || !options.Add(option.ParameterName)) return null;
            switch (option.ParameterName.ToUpperInvariant())
            {
                case "PARALLEL":
                    if (ReadValue() is not ScriptBlockExpressionAst script) return null;
                    body = script;
                    break;
                case "THROTTLELIMIT":
                    if (ReadValue() is not ConstantExpressionAst { Value: int and > 0 }) return null;
                    break;
                case "TIMEOUTSECONDS":
                    if (ReadValue() is not ConstantExpressionAst { Value: int and >= 0 }) return null;
                    break;
                case "ASJOB" or "USENEWRUNSPACE" when option.Argument is null:
                    break;
                default:
                    return null;
            }

            ExpressionAst? ReadValue() => option.Argument ?? (++i < elements.Count ? elements[i] as ExpressionAst : null);
        }
        var job = options.Contains("AsJob");
        return body is null || job && options.Contains("TimeoutSeconds") ? null : (body, job);
    }
}
