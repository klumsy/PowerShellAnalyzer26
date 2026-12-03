using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceRecordOutput
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Reserved = new(
        ["PSBase", "PSAdapted", "PSExtended", "PSObject", "PSTypeNames", "PSTypeName"], Names);

    internal abstract record Value;
    internal sealed record Fields(IReadOnlyDictionary<string, Value> Members, bool IsDictionary = false, bool CaseSensitive = false) : Value;
    internal sealed record Items(IReadOnlyList<Value> Elements) : Value;
    internal sealed record GroupMembers(Fields Element, int MaxRecords) : Value;
    internal sealed record Output(Fields Record, int MaxRecords);
    private sealed record Opaque : Value;
    internal static readonly Value Unknown = new Opaque();

    internal static bool IsStoredFieldName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 256 && !name.Any(char.IsControl) && !Reserved.Contains(name);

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
            if (block.Traps is { Count: > 0 } || ReadStatements(block.Statements, 0) is not { } flow) return null;
            maxRecords += Math.Max(flow.Continuing, flow.Returned);
        }
        return fields is null ? null : new Output(fields, maxRecords);

        Flow? ReadStatements(IEnumerable<StatementAst> statements, int depth)
        {
            if (depth >= 8) return null;
            var flow = Flow.Empty;
            foreach (var statement in statements)
            {
                if (flow.Continuing < 0) break;
                token.ThrowIfCancellationRequested();
                if (--remaining < 0) return null;
                if (statement is IfStatementAst conditional)
                {
                    if (ReadIf(conditional, depth + 1) is not { } branch) return null;
                    flow = flow.Then(branch);
                    continue;
                }
                if (statement is AssignmentStatementAst
                    {
                        Left: VariableExpressionAst { VariablePath.IsUnqualified: true },
                        Operator: TokenKind.Equals
                    } assignment && Expression(assignment.Right) is { } value && ReadValue(value, 0) is not null)
                    continue;

                var isReturn = statement is ReturnStatementAst;
                if (statement is ReturnStatementAst { Pipeline: null })
                {
                    flow = flow.Then(new(-1, 0));
                    continue;
                }
                var expression = statement is ReturnStatementAst { Pipeline: { } result } ? Expression(result) : Expression(statement);
                if (expression is not ConvertExpressionAst cast || !Names.Equals(cast.Type.TypeName.FullName, "pscustomobject") ||
                    ReadValue(cast, 0) is not Fields { IsDictionary: false, Members.Count: > 0 } record)
                    return null;
                fields = fields is null ? record : Common(fields, record) as Fields;
                if (fields is not { Members.Count: > 0 }) return null;
                flow = flow.Then(isReturn ? new(-1, 1) : new(1, -1));
            }
            return flow;
        }

        Flow? ReadIf(IfStatementAst conditional, int depth)
        {
            // An if without an else has an additional path that emits nothing and continues.
            var result = conditional.ElseClause is { } otherwise ? ReadBranch(otherwise, depth) : Flow.Empty;
            if (result is null) return null;
            foreach (var (condition, block) in conditional.Clauses)
            {
                if (Expression(condition) is not { } predicate || !IsPredicate(predicate, 0) ||
                    ReadBranch(block, depth) is not { } branch)
                    return null;
                result = result.Value.Or(branch);
            }
            return result;
        }

        Flow? ReadBranch(StatementBlockAst branch, int depth) => branch.Traps is { Count: > 0 }
            ? null : ReadStatements(branch.Statements, depth);

        bool IsPredicate(ExpressionAst expression, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth >= 12 || --valueBudget < 0) return false;
            return expression switch
            {
                ConstantExpressionAst or VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } => true,
                ParenExpressionAst paren when Expression(paren.Pipeline) is { } inner => IsPredicate(inner, depth + 1),
                UnaryExpressionAst { TokenKind: TokenKind.Not or TokenKind.Exclaim } not => IsPredicate(not.Child, depth + 1),
                BinaryExpressionAst { Operator: TokenKind.And or TokenKind.Or or TokenKind.Xor or
                    TokenKind.Ieq or TokenKind.Ceq or TokenKind.Ine or TokenKind.Cne or
                    TokenKind.Ilt or TokenKind.Clt or TokenKind.Ile or TokenKind.Cle or
                    TokenKind.Igt or TokenKind.Cgt or TokenKind.Ige or TokenKind.Cge or
                    TokenKind.Ilike or TokenKind.Clike or TokenKind.Inotlike or TokenKind.Cnotlike } binary =>
                    IsPredicate(binary.Left, depth + 1) && IsPredicate(binary.Right, depth + 1),
                _ => false
            };
        }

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
                if (key is not StringConstantExpressionAst literal || !IsStoredFieldName(literal.Value) ||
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
    internal static Value Common(Value first, Value next) => (first, next) switch
    {
        (Fields left, Fields right) when left.IsDictionary == right.IsDictionary && left.CaseSensitive == right.CaseSensitive => new Fields(
                left.Members.Where(field => right.Members.ContainsKey(field.Key))
                    .ToDictionary(field => field.Key, field => Common(field.Value, right.Members[field.Key]),
                        left.CaseSensitive ? StringComparer.Ordinal : Names),
                left.IsDictionary, left.CaseSensitive),
        (Items left, Items right) when left.Elements.Count == right.Elements.Count =>
            new Items(left.Elements.Select((item, index) => Common(item, right.Elements[index])).ToArray()),
        _ => Unknown
    };

    // Each number is an upper bound for that kind of exit; -1 means no such path.
    private readonly record struct Flow(int Continuing, int Returned)
    {
        internal static Flow Empty => new(0, -1);

        internal Flow Then(Flow next) => new(
            next.Continuing < 0 ? -1 : Continuing + next.Continuing,
            next.Returned < 0 ? Returned : Math.Max(Returned, Continuing + next.Returned));

        internal Flow Or(Flow other) => new(Math.Max(Continuing, other.Continuing), Math.Max(Returned, other.Returned));
    }
}
