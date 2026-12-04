using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceRecordOutput
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Reserved = new(
        ["PSBase", "PSAdapted", "PSExtended", "PSObject", "PSTypeNames", "PSTypeName"], Names);
    private static readonly HashSet<string> AdaptedRecordNames = typeof(PSCustomObject)
        .GetMembers(BindingFlags.Public | BindingFlags.Instance).Select(member => member.Name).ToHashSet(Names);
    private static readonly HashSet<string> ScalarCasts = new(
        ["int", "int32", "System.Int32", "long", "int64", "System.Int64", "double", "System.Double",
            "decimal", "System.Decimal", "datetime", "System.DateTime", "guid", "System.Guid"], Names);

    internal abstract record Value;
    internal sealed record Fields(IReadOnlyDictionary<string, Value> Members, bool IsDictionary = false, bool CaseSensitive = false) : Value;
    internal sealed record Items(IReadOnlyList<Value> Elements) : Value;
    internal sealed record GroupMembers(Fields Element, int MaxRecords) : Value;
    internal sealed record LiteralText(string Text) : Value;
    internal sealed record LiteralInteger(long Number, bool IsInt64) : Value;
    internal sealed record Output(Fields Record, int MaxRecords)
    {
        internal IReadOnlyList<Fields>? ExactRows { get; init; }
        internal IReadOnlyList<VariablePath> LoopBindings { get; init; } = [];
    }
    private sealed record Opaque : Value;
    internal static readonly Value Unknown = new Opaque();

    internal static bool IsStoredFieldName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 256 && !name.Any(char.IsControl) && !Reserved.Contains(name);

    internal static bool IsPipelineItem(VariableExpressionAst variable) =>
        !variable.Splatted && variable.VariablePath.IsUnqualified &&
        (variable.VariablePath.UserPath == "_" || Names.Equals(variable.VariablePath.UserPath, "PSItem"));

    internal static bool UsesBuiltinRecordCasts(Ast source) =>
        source.Find(node => node is TypeDefinitionAst type &&
            (Names.Equals(type.Name, "pscustomobject") || Names.Equals(type.Name, "ordered")), true) is null;

    internal static Fields? ReadMappedRecord(HashtableAst table, Fields input, CancellationToken token) =>
        new RecordValueReader(token, input).ReadFields(table, 0, dictionary: false);

    internal static bool IsInertLiteral(ExpressionAst value) =>
        new RecordValueReader(CancellationToken.None, literalsOnly: true).ReadValue(value, 0) is not null;

    internal static Output? ReadPowerShellDataFile(string text, CancellationToken token)
    {
        if (text.Length > 32_768 ||
            PowerShellScriptParseService.ParseGuardedEditorSource(text, out _, out var errors) is not
            { Attributes.Count: 0, UsingStatements.Count: 0, ParamBlock: null, DynamicParamBlock: null, BeginBlock: null,
                ProcessBlock: null, CleanBlock: null, EndBlock: { Unnamed: true, Traps: null or { Count: 0 }, Statements: [var statement] } } ||
            errors.Length != 0 || Expression(statement) is not HashtableAst table)
            return null;

        var value = new RecordValueReader(token, literalsOnly: true, dataFile: true).ReadValue(table, 0);
        return value is Fields fields ? new(fields, 1) : null;
    }

    internal static Value? ReadStoredLiteral(ExpressionAst expression, CancellationToken token) =>
        new RecordValueReader(token, literalsOnly: true).ReadValue(expression, 0);

    internal static Output? AddStoredNotes(IReadOnlyList<Fields> rows, Fields notes, bool force)
    {
        if (rows.Count is < 1 or > 32 || notes.Members.Keys.Any(name =>
                !IsStoredFieldName(name) || !force && AdaptedRecordNames.Contains(name))) return null;
        var updated = new List<Fields>(rows.Count);
        Fields? common = null;
        foreach (var row in rows)
        {
            if (row.IsDictionary || row.CaseSensitive) return null;
            var fields = new Dictionary<string, Value>(row.Members, Names);
            foreach (var (name, value) in notes.Members)
            {
                if (force) fields.Remove(name);
                if (!fields.TryAdd(name, value)) return null;
            }
            var record = new Fields(fields);
            updated.Add(record);
            common = common is null ? record : (Fields)Common(common, record);
        }
        return new(common!, updated.Count) { ExactRows = updated };
    }

    internal static Output? ReadLiteralInput(ExpressionAst expression, CancellationToken token, bool allowEmptyRecords = false,
        bool allowDictionaryRecords = false)
    {
        var value = ReadStoredLiteral(expression, token);
        if (value is Fields { IsDictionary: false } record && (allowEmptyRecords || record.Members.Count > 0))
            return new(record, 1) { ExactRows = [record] };
        if (value is not Items { Elements.Count: > 0 } rows) return null;
        Fields? common = null;
        var exact = new List<Fields>(rows.Elements.Count);
        foreach (var row in rows.Elements)
        {
            if (row is not Fields fields || fields.IsDictionary && !allowDictionaryRecords) return null;
            exact.Add(fields);
            common = common is null ? fields : Common(common, fields) as Fields;
            if (common is null || !allowEmptyRecords && common.Members.Count == 0) return null;
        }
        return common is null ? null : new(common, exact.Count) { ExactRows = exact };
    }

    internal static Value? ReadMember(Value? value, string name, bool isIndex = false) =>
        value is Fields fields && (!isIndex || fields.IsDictionary) ? fields.Members.GetValueOrDefault(name) : null;

    internal static Value? ReadIndex(Value? value, int index) => value switch
    {
        Items sequence when index >= 0 && index < sequence.Elements.Count => sequence.Elements[index],
        GroupMembers sequence when index >= 0 && index < sequence.MaxRecords => sequence.Element,
        _ => null
    };

    internal static Output? Read(ScriptBlockAst body, CancellationToken token)
    {
        if (body.DynamicParamBlock is not null || body.CleanBlock is not null || !CanRead(body))
            return null;

        var blocks = new[] { body.BeginBlock, body.ProcessBlock, body.EndBlock }.OfType<NamedBlockAst>().ToArray();
        if (blocks.Any(block => block.Traps is { Count: > 0 }) ||
            ReadEmissions(blocks.Select(block => block.Statements), allowReturn: true, token) is not { } output)
            return null;
        return output with { ExactRows = ReadExactEmissions() };

        IReadOnlyList<Fields>? ReadExactEmissions()
        {
            if (body is not { Attributes.Count: 0, ParamBlock: null, BeginBlock: null, ProcessBlock: null,
                    EndBlock: { Unnamed: true, Statements.Count: > 0 } end } ||
                body.Parent is FunctionDefinitionAst { IsFilter: true } or FunctionDefinitionAst { Parameters.Count: > 0 })
                return null;
            var literals = new RecordValueReader(token, literalsOnly: true);
            var result = new List<Fields>(end.Statements.Count);
            foreach (var statement in end.Statements)
            {
                if (Expression(statement) is not { } expression ||
                    literals.ReadValue(expression, 0) is not Fields { IsDictionary: false } row) return null;
                result.Add(row);
            }
            return result;
        }
    }

    internal static bool IsControlFlowAssignment(StatementAst statement) =>
        statement is IfStatementAst or SwitchStatementAst or TryStatementAst || GetEmittingLoop(statement) is not null;

    internal static Output? ReadControlFlowAssignment(StatementAst statement, CancellationToken token) =>
        IsControlFlowAssignment(statement) && CanRead(statement) ? ReadEmissions([[statement]], allowReturn: false, token) : null;

    private static bool CanRead(Ast body)
    {
        if (body.Extent.EndOffset - body.Extent.StartOffset > 32_768 ||
            !body.Extent.Text.Contains("pscustomobject", StringComparison.OrdinalIgnoreCase)) return false;
        while (body.Parent is { } parent) body = parent;
        return UsesBuiltinRecordCasts(body);
    }

    private static Output? ReadEmissions(IEnumerable<IReadOnlyList<StatementAst>> blocks, bool allowReturn, CancellationToken token)
    {
        Fields? fields = null;
        var remaining = 32;
        var activeItems = new Dictionary<string, Value>(Names);
        var loopBindings = new Dictionary<string, VariablePath>(Names);
        var reader = new RecordValueReader(token, loopItems: activeItems);
        var maxRecords = 0;
        foreach (var statements in blocks)
        {
            if (ReadStatements(statements, 0) is not { } flow) return null;
            maxRecords = Flow.Add(maxRecords, flow.MaxEmitted);
        }
        return fields is null ? null : new Output(fields, maxRecords) { LoopBindings = loopBindings.Values.ToArray() };

        Flow? ReadStatements(IEnumerable<StatementAst> statements, int depth, bool inIteration = false)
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
                    if (ReadIf(conditional, depth + 1, inIteration) is not { } branch) return null;
                    flow = flow.Then(branch);
                    continue;
                }
                if (statement is SwitchStatementAst selection)
                {
                    if (ReadSwitch(selection, depth + 1) is not { } branch) return null;
                    flow = flow.Then(branch);
                    continue;
                }
                if (statement is TryStatementAst attempt)
                {
                    if (ReadTry(attempt, depth + 1, inIteration) is not { } branch) return null;
                    flow = flow.Then(branch);
                    continue;
                }
                if (GetEmittingLoop(statement) is { } loop)
                {
                    if (ReadForEach(loop, depth + 1) is not { } body) return null;
                    flow = flow.Then(body);
                    continue;
                }
                if (inIteration && statement is BreakStatementAst { Label: null } or ContinueStatementAst { Label: null })
                {
                    flow = flow.Then(statement is BreakStatementAst ? new(-1, -1, Broken: 0) : new(-1, -1, NextItem: 0));
                    continue;
                }
                if (statement is AssignmentStatementAst
                    {
                        Left: VariableExpressionAst { VariablePath.IsUnqualified: true } assigned,
                        Operator: TokenKind.Equals
                    } assignment && Expression(assignment.Right) is { } value &&
                    (reader.ReadValue(value, 0) is not null ||
                     value is ConvertExpressionAst castValue && ScalarCasts.Contains(castValue.Type.TypeName.FullName) &&
                     reader.ReadValue(castValue.Child, 0) is not null))
                {
                    if (activeItems.ContainsKey(assigned.VariablePath.UserPath)) return null;
                    flow = flow.Then(Flow.Empty.Or(Flow.Fault));
                    continue;
                }
                if (statement is ThrowStatementAst fault)
                {
                    if (fault.Pipeline is { } payload && (Expression(payload) is not { } reason || reader.ReadValue(reason, 0) is null))
                        return null;
                    flow = flow.Then(Flow.Fault);
                    continue;
                }

                var isReturn = statement is ReturnStatementAst;
                // A return in the right-hand side exits the containing scope, not the assignment.
                if (isReturn && !allowReturn) return null;
                if (statement is ReturnStatementAst { Pipeline: null })
                {
                    flow = flow.Then(new(-1, 0));
                    continue;
                }
                var expression = statement is ReturnStatementAst { Pipeline: { } result } ? Expression(result) : Expression(statement);
                if (expression is not ConvertExpressionAst cast || !Names.Equals(cast.Type.TypeName.FullName, "pscustomobject") ||
                    reader.ReadValue(cast, 0) is not Fields { IsDictionary: false, Members.Count: > 0 } record)
                    return null;
                fields = fields is null ? record : Common(fields, record) as Fields;
                if (fields is not { Members.Count: > 0 }) return null;
                flow = flow.Then((isReturn ? new Flow(-1, 1) : new Flow(1, -1)).Or(Flow.Fault));
            }
            return flow;
        }

        Flow? ReadForEach(ForEachStatementAst loop, int depth)
        {
            var path = loop.Variable.VariablePath;
            if (!IsRecordLoop(loop) || activeItems.ContainsKey(path.UserPath) ||
                ReadLoopInput(loop, reader, loopBindings, token) is not { } seed) return null;
            if (seed.Count == 0) return Flow.Empty;
            loopBindings.TryAdd(path.UserPath, path);
            activeItems.Add(path.UserPath, seed.Item);
            try { return ReadBranch(loop.Body, depth, inIteration: true)?.CompleteIteration(seed.Count); }
            finally { activeItems.Remove(path.UserPath); }
        }

        Flow? ReadIf(IfStatementAst conditional, int depth, bool inIteration)
        {
            // An if without an else has an additional path that emits nothing and continues.
            var result = conditional.ElseClause is { } otherwise ? ReadBranch(otherwise, depth, inIteration) : Flow.Empty;
            if (result is null) return null;
            foreach (var (condition, block) in conditional.Clauses)
            {
                if (Expression(condition) is not { } predicate || !IsPredicate(predicate, 0) ||
                    ReadBranch(block, depth, inIteration) is not { } branch)
                    return null;
                result = result.Value.Or(branch);
            }
            return result.Value.Or(Flow.Fault);
        }

        Flow? ReadTry(TryStatementAst attempt, int depth, bool inIteration)
        {
            if (attempt.CatchClauses.Count > 32 || ReadBranch(attempt.Body, depth, inIteration) is not { } body) return null;
            var result = body with { Faulted = -1 };
            var catchesAll = false;
            foreach (var clause in attempt.CatchClauses)
            {
                if (--remaining < 0) return null;
                token.ThrowIfCancellationRequested();
                if (body.Faulted < 0) break;
                if (ReadBranch(clause.Body, depth, inIteration) is not { } handler) return null;
                // A handler sees the original fault, not output or a rethrow from a sibling handler.
                result = result.Or(new Flow(body.Faulted, -1).Then(handler));
                if (clause.IsCatchAll)
                {
                    catchesAll = true;
                    break;
                }
            }

            if (!catchesAll) result = result.Or(new(-1, -1, Faulted: body.Faulted));
            if (attempt.Finally is not { } cleanup) return result;
            return ReadBranch(cleanup, depth, inIteration: false) is { } final ? result.WithFinally(final) : null;
        }

        Flow? ReadSwitch(SwitchStatementAst selection, int depth)
        {
            const SwitchFlags supported = SwitchFlags.Exact | SwitchFlags.Wildcard | SwitchFlags.Regex | SwitchFlags.CaseSensitive;
            if (!string.IsNullOrEmpty(selection.Label) || (selection.Flags & ~supported) != 0 || selection.Clauses.Count > 32 ||
                Expression(selection.Condition) is not { } input || ReadSwitchInputCount(input, 0) is not { } iterations)
                return null;
            if (iterations == 0) return Flow.Empty;

            var fallback = selection.Default is { } otherwise ? ReadBranch(otherwise, depth, inIteration: true) : Flow.Empty;
            if (fallback is null) return null;
            var matched = new Flow(-1, -1);
            foreach (var (key, block) in selection.Clauses)
            {
                if (!IsSwitchClause(key) || ReadBranch(block, depth, inIteration: true) is not { } branch)
                    return null;
                // More than one clause can match. Default runs only if none have matched.
                matched = matched.Or(matched.Then(branch.Or(Flow.Fault))).Or(branch);
            }
            var result = matched.Or(fallback.Value).Or(Flow.Fault).CompleteIteration(iterations);
            return iterations == int.MaxValue ? result.Or(new(-1, -1, Faulted: result.Continuing)) : result;
        }

        int? ReadSwitchInputCount(ExpressionAst input, int depth)
        {
            if (!reader.TrySpend(depth)) return null;
            return input switch
            {
                ConstantExpressionAst => 1,
                VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } => int.MaxValue,
                ParenExpressionAst paren when Expression(paren.Pipeline) is { } inner => ReadSwitchInputCount(inner, depth + 1),
                ArrayLiteralAst { Elements.Count: <= 32 } array when array.Elements.All(element => element is ConstantExpressionAst) =>
                    array.Elements.Count,
                ArrayExpressionAst { SubExpression: { Traps: null or { Count: 0 }, Statements.Count: 0 } } => 0,
                ArrayExpressionAst { SubExpression: { Traps: null or { Count: 0 }, Statements: [var item] } }
                    when Expression(item) is { } element => ReadSwitchInputCount(element, depth + 1),
                _ => null
            };
        }

        bool IsSwitchClause(ExpressionAst expression) => expression is ConstantExpressionAst ||
            expression is ScriptBlockExpressionAst { ScriptBlock: { UsingStatements.Count: 0, Attributes.Count: 0, ParamBlock: null,
                BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null, CleanBlock: null,
                EndBlock: { Unnamed: true, Traps: null or { Count: 0 }, Statements: [var predicate] } } } &&
            Expression(predicate) is { } condition && IsPredicate(condition, 0);

        Flow? ReadBranch(StatementBlockAst branch, int depth, bool inIteration) => branch.Traps is { Count: > 0 }
            ? null : ReadStatements(branch.Statements, depth, inIteration);

        bool IsPredicate(ExpressionAst expression, int depth)
        {
            if (!reader.TrySpend(depth)) return false;
            return expression switch
            {
                ConstantExpressionAst or VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } => true,
                ParenExpressionAst paren when Expression(paren.Pipeline) is { } inner => IsPredicate(inner, depth + 1),
                UnaryExpressionAst { TokenKind: TokenKind.Not or TokenKind.Exclaim } not => IsPredicate(not.Child, depth + 1),
                MemberExpressionAst or IndexExpressionAst when activeItems.Count > 0 => reader.ReadValue(expression, depth + 1) is not null,
                BinaryExpressionAst { Operator: TokenKind.And or TokenKind.Or or TokenKind.Xor or
                    TokenKind.Ieq or TokenKind.Ceq or TokenKind.Ine or TokenKind.Cne or
                    TokenKind.Ilt or TokenKind.Clt or TokenKind.Ile or TokenKind.Cle or
                    TokenKind.Igt or TokenKind.Cgt or TokenKind.Ige or TokenKind.Cge or
                    TokenKind.Ilike or TokenKind.Clike or TokenKind.Inotlike or TokenKind.Cnotlike } binary =>
                    IsPredicate(binary.Left, depth + 1) && IsPredicate(binary.Right, depth + 1),
                _ => false
            };
        }
    }

    private sealed class RecordValueReader(CancellationToken token, Fields? mapInput = null, bool literalsOnly = false,
        bool dataFile = false, IReadOnlyDictionary<string, Value>? loopItems = null)
    {
        private int _remaining = 1024;
        private bool AllowsOpaqueExpressions => mapInput is null && !literalsOnly;
        private bool CanReadBoundMember => mapInput is not null || loopItems?.Count > 0;

        internal bool IsLoopReceiver(ExpressionAst expression, int depth) => depth < 12 && expression switch
        {
            VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } variable =>
                loopItems?.ContainsKey(variable.VariablePath.UserPath) == true,
            MemberExpressionAst { Static: false } member when member is not InvokeMemberExpressionAst => IsLoopReceiver(member.Expression, depth + 1),
            IndexExpressionAst index => IsLoopReceiver(index.Target, depth + 1),
            ParenExpressionAst paren when Expression(paren.Pipeline) is { } inner => IsLoopReceiver(inner, depth + 1),
            _ => false
        };

        internal bool TrySpend(int depth)
        {
            token.ThrowIfCancellationRequested();
            return depth < 12 && --_remaining >= 0;
        }

        internal Value? ReadValue(ExpressionAst value, int depth)
        {
            if (!TrySpend(depth)) return null;
            switch (value)
            {
                case StringConstantExpressionAst text when literalsOnly:
                    return new LiteralText(text.Value);
                case ConstantExpressionAst { Value: int integer } when literalsOnly:
                    return new LiteralInteger(integer, IsInt64: false);
                case ConstantExpressionAst { Value: long integer } when literalsOnly:
                    return new LiteralInteger(integer, IsInt64: true);
                case ConstantExpressionAst:
                    return Unknown;
                case VariableExpressionAst variable when mapInput is not null && IsPipelineItem(variable):
                    return mapInput;
                case VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } item
                    when loopItems?.TryGetValue(item.VariablePath.UserPath, out var binding) == true:
                    return binding;
                case VariableExpressionAst { Splatted: false } variable when AllowsOpaqueExpressions ||
                    variable.VariablePath.IsUnqualified && variable.VariablePath.UserPath is var name &&
                    (Names.Equals(name, "null") || Names.Equals(name, "true") || Names.Equals(name, "false")):
                    return Unknown;
                case ExpandableStringExpressionAst text when AllowsOpaqueExpressions &&
                    text.NestedExpressions.All(item => item is VariableExpressionAst { Splatted: false }):
                    return Unknown;
                case ParenExpressionAst paren when Expression(paren.Pipeline) is { } item:
                    return ReadValue(item, depth + 1);
                case BinaryExpressionAst binary when AllowsOpaqueExpressions && ReadValue(binary.Left, depth + 1) is not null &&
                                                     ReadValue(binary.Right, depth + 1) is not null:
                    return Unknown;
                case MemberExpressionAst { Static: false, Member: StringConstantExpressionAst property } member
                    when CanReadBoundMember && member is not InvokeMemberExpressionAst:
                    return ReadMember(ReadValue(member.Expression, depth + 1), property.Value);
                case IndexExpressionAst { Index: StringConstantExpressionAst key } index when CanReadBoundMember:
                    return ReadMember(ReadValue(index.Target, depth + 1), key.Value, isIndex: true);
                case IndexExpressionAst { Index: ConstantExpressionAst { Value: int and >= 0 and var offset } } index when CanReadBoundMember:
                    return ReadIndex(ReadValue(index.Target, depth + 1), offset);
                case ConvertExpressionAst { Child: HashtableAst table } cast when !dataFile && Names.Equals(cast.Type.TypeName.FullName, "pscustomobject"):
                    return ReadFields(table, depth, dictionary: false);
                case ConvertExpressionAst { Child: HashtableAst table } cast when !dataFile && Names.Equals(cast.Type.TypeName.FullName, "ordered"):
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
                    case Fields or LiteralText or LiteralInteger:
                    case Opaque when child is ConstantExpressionAst or ExpandableStringExpressionAst:
                    case Opaque when dataFile && child is VariableExpressionAst:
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

        internal Fields? ReadFields(HashtableAst table, int depth, bool dictionary)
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
    private readonly record struct Flow(int Continuing, int Returned, int Broken = -1, int NextItem = -1, int Faulted = -1)
    {
        internal static Flow Empty => new(0, -1);
        internal static Flow Fault => new(-1, -1, Faulted: 0);
        internal int MaxEmitted => Math.Max(Math.Max(Continuing, Returned), Math.Max(Math.Max(Broken, NextItem), Faulted));

        internal Flow Then(Flow next) => new(
            Add(Continuing, next.Continuing),
            Math.Max(Returned, Add(Continuing, next.Returned)),
            Math.Max(Broken, Add(Continuing, next.Broken)),
            Math.Max(NextItem, Add(Continuing, next.NextItem)),
            Math.Max(Faulted, Add(Continuing, next.Faulted)));

        internal Flow Or(Flow other) => new(Math.Max(Continuing, other.Continuing), Math.Max(Returned, other.Returned),
            Math.Max(Broken, other.Broken), Math.Max(NextItem, other.NextItem), Math.Max(Faulted, other.Faulted));

        internal Flow WithFinally(Flow cleanup) => new(Add(Continuing, cleanup.Continuing),
            Math.Max(Add(Returned, cleanup.Continuing), Add(MaxEmitted, cleanup.Returned)),
            Math.Max(Add(Broken, cleanup.Continuing), Add(MaxEmitted, cleanup.Broken)),
            Math.Max(Add(NextItem, cleanup.Continuing), Add(MaxEmitted, cleanup.NextItem)),
            Math.Max(Add(Faulted, cleanup.Continuing), Add(MaxEmitted, cleanup.Faulted)));

        internal Flow CompleteIteration(int iterations)
        {
            var nextItem = Math.Max(Continuing, NextItem);
            // A break exits the iteration; a return bypasses statements after it. Either can follow earlier items.
            var prefix = Multiply(Math.Max(nextItem, 0), iterations - 1);
            var result = new Flow(Math.Max(Multiply(nextItem, iterations), Add(prefix, Broken)), Add(prefix, Returned),
                Faulted: Add(prefix, Faulted));
            return iterations == int.MaxValue ? result.Or(Empty) : result;
        }

        internal static int Add(int first, int second) => first < 0 || second < 0 ? -1 : (int)Math.Min((long)first + second, int.MaxValue);

        private static int Multiply(int count, int iterations) => count < 0 ? -1 : (int)Math.Min((long)count * iterations, int.MaxValue);
    }
}
