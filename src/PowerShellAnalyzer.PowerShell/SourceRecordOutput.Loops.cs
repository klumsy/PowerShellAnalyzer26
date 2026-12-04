using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceRecordOutput
{
    private const int MaximumLiteralIterations = 4096;
    private static readonly HashSet<string> AutomaticLoopVariables = new(Names)
    {
        "_", "args", "Error", "false", "foreach", "HOME", "Host", "input", "LastExitCode", "Matches", "MyInvocation", "null",
        "PID", "PROFILE", "PWD", "switch", "this", "true"
    };

    internal static ForEachStatementAst? GetEmittingLoop(StatementAst statement) => statement as ForEachStatementAst ??
        (Expression(statement) is ArrayExpressionAst
            { SubExpression: { Traps: null or { Count: 0 }, Statements: [ForEachStatementAst loop] } } ? loop : null);

    internal static bool IsLoopLiteralInitializer(StatementAst statement, CancellationToken token) =>
        statement is AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst target } assignment &&
        IsOrdinaryVariable(target) && Expression(assignment.Right) is { } expression &&
        ReadLiteralLoopInput(expression, new RecordValueReader(token, literalsOnly: true), 0) is not null;

    private static bool IsRecordLoop(ForEachStatementAst loop) => loop is
        { Label: null or "", Flags: ForEachFlags.None, ThrottleLimit: null } && IsOrdinaryVariable(loop.Variable) &&
        !HasConstrainedBinding(loop, loop.Variable);

    private static bool IsOrdinaryVariable(VariableExpressionAst variable) =>
        !variable.Splatted && variable.VariablePath.IsUnqualified &&
        CommandSignatureContext.IsBareName(variable.VariablePath.UserPath) &&
        !variable.VariablePath.UserPath.StartsWith("PS", StringComparison.OrdinalIgnoreCase) &&
        !AutomaticLoopVariables.Contains(variable.VariablePath.UserPath);

    private static bool HasConstrainedBinding(ForEachStatementAst loop, VariableExpressionAst variable)
    {
        Ast? owner = loop.Parent;
        while (owner is not null and not ScriptBlockAst) owner = owner.Parent;
        if (owner is not ScriptBlockAst scope) return true;
        var name = variable.VariablePath.UserPath;
        return (scope.ParamBlock?.Parameters ?? (scope.Parent as FunctionDefinitionAst)?.Parameters)?.Any(parameter =>
                   CalculatedPipelineCompletion.SameVariableName(parameter.Name, name)) == true ||
               scope.Find(node => node is AssignmentStatementAst { Left: AttributedExpressionAst target } &&
                   target.Find(item => item is VariableExpressionAst declared && CalculatedPipelineCompletion.SameVariableName(declared, name),
                       searchNestedScriptBlocks: false) is not null, searchNestedScriptBlocks: false) is not null;
    }

    private static (int Count, Value Item)? ReadLoopInput(ForEachStatementAst loop, RecordValueReader reader,
        Dictionary<string, VariablePath> watched, CancellationToken token)
    {
        if (Expression(loop.Condition) is not { } source) return null;
        var literalReader = new RecordValueReader(token, literalsOnly: true);
        if (ReadLiteralLoopInput(source, literalReader, 0) is { } literal) return literal;

        // An inner loop can enumerate the verified members of an outer loop's item, not an opaque getter.
        if (reader.IsLoopReceiver(source, 0))
            return reader.ReadValue(source, 0) is { } mapped && mapped is Items or Fields or LiteralText ? AsLoopInput(mapped) : null;

        if (source is not VariableExpressionAst variable || !IsOrdinaryVariable(variable) || HasConstrainedBinding(loop, variable)) return null;
        Ast use = loop;
        if (loop.Parent is StatementBlockAst { Parent: ArrayExpressionAst { Parent: CommandExpressionAst expression } })
            use = expression;
        if (CalculatedPipelineCompletion.FindPriorAssignment(use, variable, _ => false,
                statement => IsLoopLiteralInitializer(statement, token)) is not { } assigned ||
            Expression(assigned.Right) is not { } initializer || ReadLiteralLoopInput(initializer, literalReader, 0) is not { } input)
            return null;
        watched.TryAdd(variable.VariablePath.UserPath, variable.VariablePath);
        return input;
    }

    private static (int Count, Value Item)? ReadLiteralLoopInput(ExpressionAst source, RecordValueReader literals, int depth)
    {
        if (!literals.TrySpend(depth)) return null;
        if (source is ParenExpressionAst paren && Expression(paren.Pipeline) is { } child)
            return ReadLiteralLoopInput(child, literals, depth + 1);
        if (source is VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } empty &&
            Names.Equals(empty.VariablePath.UserPath, "null")) return (0, Unknown);
        if (source is BinaryExpressionAst { Operator: TokenKind.DotDot } range &&
            LiteralInt(range.Left) is { } start && LiteralInt(range.Right) is { } end)
        {
            var count = Math.Abs((long)end - start) + 1;
            return count <= MaximumLiteralIterations ? ((int)count, Unknown) : null;
        }
        if (literals.ReadValue(source, depth + 1) is { } value && value is Items or Fields or LiteralText) return AsLoopInput(value);
        if (source is ConstantExpressionAst || source is VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } flag &&
            (Names.Equals(flag.VariablePath.UserPath, "true") || Names.Equals(flag.VariablePath.UserPath, "false"))) return (1, Unknown);
        // A materialized range is still a single, entirely literal iteration source.
        if (source is ArrayExpressionAst { SubExpression: { Traps: null or { Count: 0 }, Statements: [var only] } } &&
            Expression(only) is BinaryExpressionAst { Operator: TokenKind.DotDot } rangeExpression)
            return ReadLiteralLoopInput(rangeExpression, literals, depth + 1);
        return null;
    }

    private static (int Count, Value Item) AsLoopInput(Value value) => value is Items sequence
        ? (sequence.Elements.Count, sequence.Elements.Count == 0 ? Unknown : sequence.Elements.Aggregate(Common))
        : (1, value);

    private static int? LiteralInt(ExpressionAst expression) => expression switch
    {
        ConstantExpressionAst { Value: int number } => number,
        UnaryExpressionAst { TokenKind: TokenKind.Minus, Child: ConstantExpressionAst { Value: int number and >= 0 } } => -number,
        _ => null
    };
}
