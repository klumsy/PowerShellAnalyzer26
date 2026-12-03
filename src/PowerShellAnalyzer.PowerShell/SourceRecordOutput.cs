using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static class SourceRecordOutput
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Reserved = new(
        ["PSBase", "PSAdapted", "PSExtended", "PSObject", "PSTypeNames", "PSTypeName"], Names);

    internal abstract record Value;
    internal sealed record Fields(IReadOnlyDictionary<string, Value> Members, bool IsDictionary = false) : Value;
    internal sealed record Items(IReadOnlyList<Value> Elements) : Value;
    internal sealed record Output(Fields Record, int MaxRecords);
    private sealed record Opaque : Value;
    private static readonly Value Unknown = new Opaque();

    internal static Output? Read(ScriptBlockAst body, CancellationToken token)
    {
        if (!body.Extent.Text.Contains("pscustomobject", StringComparison.OrdinalIgnoreCase) ||
            body.Extent.EndOffset - body.Extent.StartOffset > 32_768 ||
            body.DynamicParamBlock is not null || body.CleanBlock is not null)
            return null;

        Ast source = body;
        while (source.Parent is { } parent) source = parent;
        if (source.Find(node => node is TypeDefinitionAst type &&
            (Names.Equals(type.Name, "pscustomobject") || Names.Equals(type.Name, "ordered")), true) is not null)
            return null;

        Fields? fields = null;
        var remaining = 32;
        var valueBudget = 1024;
        var maxRecords = 0;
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
                    } assignment && Expression(assignment.Right) is { } value && ReadValue(value, 0) is not null)
                    continue;

                // Only emit a shape when all ordinary success-stream records have the same keys.
                var expression = statement is ReturnStatementAst { Pipeline: { } result } ? Expression(result) : Expression(statement);
                if (expression is not ConvertExpressionAst cast || !Names.Equals(cast.Type.TypeName.FullName, "pscustomobject") ||
                    ReadValue(cast, 0) is not Fields { IsDictionary: false, Members.Count: > 0 } record)
                    return null;
                fields = fields is null ? record : Common(fields, record) as Fields;
                if (fields is null) return null;
                maxRecords++;
            }
        }
        return fields is null ? null : new Output(fields, maxRecords);

        Value? ReadValue(ExpressionAst value, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth >= 12 || --valueBudget < 0) return null;
            switch (value)
            {
                case ConstantExpressionAst or VariableExpressionAst { Splatted: false }:
                    return Unknown;
                case ExpandableStringExpressionAst text when text.NestedExpressions.All(item => item is VariableExpressionAst { Splatted: false }):
                    return Unknown;
                case ParenExpressionAst paren when Expression(paren.Pipeline) is { } item:
                    return ReadValue(item, depth + 1);
                case BinaryExpressionAst binary when ReadValue(binary.Left, depth + 1) is not null &&
                                                     ReadValue(binary.Right, depth + 1) is not null:
                    return Unknown;
                case ConvertExpressionAst { Child: HashtableAst table } cast when Names.Equals(cast.Type.TypeName.FullName, "pscustomobject"):
                    return ReadFields(table, depth, dictionary: false);
                case ConvertExpressionAst { Child: HashtableAst table } cast when Names.Equals(cast.Type.TypeName.FullName, "ordered"):
                    return ReadFields(table, depth, dictionary: true);
                case HashtableAst table:
                    return ReadFields(table, depth, dictionary: true);
                case ArrayLiteralAst { Elements.Count: <= 128 } array:
                {
                    var values = new List<Value>(array.Elements.Count);
                    foreach (var element in array.Elements)
                    {
                        if (ReadValue(element, depth + 1) is not { } elementValue) return null;
                        values.Add(elementValue);
                    }
                    return new Items(values);
                }
                case ArrayExpressionAst { SubExpression: { Traps: null or { Count: 0 }, Statements.Count: <= 128 } arrayBody }:
                    return ReadArray(arrayBody, depth);
                default:
                    return null;
            }
        }

        Value? ReadArray(StatementBlockAst block, int depth)
        {
            var items = new List<Value>();
            var hasUnknownCardinality = false;
            foreach (var statement in block.Statements)
            {
                if (Expression(statement) is not { } child || ReadValue(child, depth + 1) is not { } value) return null;
                switch (value)
                {
                    case Items sequence:
                        items.AddRange(sequence.Elements);
                        break;
                    case Fields:
                    case Opaque when child is ConstantExpressionAst or ExpandableStringExpressionAst:
                        items.Add(value);
                        break;
                    default:
                        // A variable or operator can emit any number of values and shift later indexes.
                        hasUnknownCardinality = true;
                        break;
                }
                if (items.Count > 128) return null;
            }
            return hasUnknownCardinality ? Unknown : new Items(items);
        }

        Fields? ReadFields(HashtableAst table, int depth, bool dictionary)
        {
            if (table.KeyValuePairs.Count > 128) return null;
            var members = new Dictionary<string, Value>(Names);
            foreach (var (key, item) in table.KeyValuePairs)
            {
                if (key is not StringConstantExpressionAst literal ||
                    string.IsNullOrWhiteSpace(literal.Value) || literal.Value.Length > 256 ||
                    literal.Value.Any(char.IsControl) || Reserved.Contains(literal.Value) ||
                    Expression(item) is not { } fieldValue || ReadValue(fieldValue, depth + 1) is not { } value ||
                    !members.TryAdd(literal.Value, value))
                    return null;
            }
            return new(members, dictionary);
        }
    }

    private static ExpressionAst? Expression(StatementAst statement) => statement switch
    {
        PipelineAst { Background: false, PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } item] } => item.Expression,
        CommandExpressionAst { Redirections.Count: 0 } item => item.Expression,
        _ => null
    };

    // Keep a nested branch only when all possible result records agree on its shape.
    private static Value Common(Value first, Value next) => (first, next) switch
    {
        (Fields left, Fields right) when left.IsDictionary == right.IsDictionary && left.Members.Count == right.Members.Count &&
            left.Members.Keys.All(right.Members.ContainsKey) => new Fields(
                left.Members.ToDictionary(field => field.Key, field => Common(field.Value, right.Members[field.Key]), Names),
                left.IsDictionary),
        (Items left, Items right) when left.Elements.Count == right.Elements.Count =>
            new Items(left.Elements.Select((item, index) => Common(item, right.Elements[index])).ToArray()),
        _ => Unknown
    };
}
