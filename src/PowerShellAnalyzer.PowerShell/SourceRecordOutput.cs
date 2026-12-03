using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static class SourceRecordOutput
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Reserved = new(
        ["PSBase", "PSAdapted", "PSExtended", "PSObject", "PSTypeNames", "PSTypeName"], Names);

    internal static string[]? Read(ScriptBlockAst body, CancellationToken token)
    {
        if (!body.Extent.Text.Contains("pscustomobject", StringComparison.OrdinalIgnoreCase) ||
            body.Extent.EndOffset - body.Extent.StartOffset > 32_768 ||
            body.DynamicParamBlock is not null || body.CleanBlock is not null)
            return null;

        Ast source = body;
        while (source.Parent is { } parent) source = parent;
        if (source.Find(node => node is TypeDefinitionAst type && Names.Equals(type.Name, "pscustomobject"), true) is not null)
            return null;

        string[]? fields = null;
        var remaining = 32;
        foreach (var block in new[] { body.BeginBlock, body.ProcessBlock, body.EndBlock })
        {
            if (block is null) continue;
            if (block.Traps is { Count: > 0 }) return null;
            foreach (var statement in block.Statements)
            {
                token.ThrowIfCancellationRequested();
                if (--remaining < 0) return null;
                if (statement is AssignmentStatementAst
                    {
                        Left: VariableExpressionAst { VariablePath.IsUnqualified: true },
                        Operator: TokenKind.Equals
                    } assignment && Expression(assignment.Right) is { } value && IsValue(value, 0))
                    continue;

                // Only emit a shape when all ordinary success-stream records have the same keys.
                var expression = statement is ReturnStatementAst { Pipeline: { } result } ? Expression(result) : Expression(statement);
                if (expression is not ConvertExpressionAst { Child: HashtableAst { KeyValuePairs.Count: > 0 and <= 128 } table } cast ||
                    !Names.Equals(cast.Type.TypeName.FullName, "pscustomobject"))
                    return null;

                var names = new HashSet<string>(Names);
                foreach (var (key, item) in table.KeyValuePairs)
                {
                    if (key is not StringConstantExpressionAst literal ||
                        string.IsNullOrWhiteSpace(literal.Value) || literal.Value.Length > 256 ||
                        literal.Value.Any(char.IsControl) || Reserved.Contains(literal.Value) || !names.Add(literal.Value) ||
                        Expression(item) is not { } fieldValue || !IsValue(fieldValue, 0))
                        return null;
                }
                if (fields is null) fields = [.. names];
                else if (!names.SetEquals(fields)) return null;
            }
        }
        return fields;
    }

    private static ExpressionAst? Expression(StatementAst statement) => statement switch
    {
        PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } item] } => item.Expression,
        CommandExpressionAst { Redirections.Count: 0 } item => item.Expression,
        _ => null
    };

    private static bool IsValue(ExpressionAst value, int depth) => depth < 12 && (value switch
    {
        ConstantExpressionAst or VariableExpressionAst { Splatted: false } => true,
        ExpandableStringExpressionAst text => text.NestedExpressions.All(item => item is VariableExpressionAst { Splatted: false }),
        ParenExpressionAst paren => Expression(paren.Pipeline) is { } item && IsValue(item, depth + 1),
        ArrayLiteralAst array => array.Elements.All(item => IsValue(item, depth + 1)),
        BinaryExpressionAst binary => IsValue(binary.Left, depth + 1) && IsValue(binary.Right, depth + 1),
        _ => false
    });
}
