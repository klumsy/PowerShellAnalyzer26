using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private delegate bool? StoredPredicate(SourceRecordOutput.Fields row);

    private static Shape.Record? ApplyLiteralFilter(Shape.Record input, CommandAst command, CancellationToken token)
    {
        if (input.ExactRows is not { Count: > 0 and <= 128 } records || ReadFilter(command, token) is not { } predicate)
            return null;

        var selected = new List<SourceRecordOutput.Fields>();
        foreach (var row in records)
        {
            token.ThrowIfCancellationRequested();
            // Do not infer which adapted property a dictionary field would bind to.
            if (row.IsDictionary || predicate(row) is not { } match) return null;
            if (match) selected.Add(row);
        }
        return input with
        {
            Fields = CommonFields(selected) ?? input.Fields,
            MaxRecords = selected.Count,
            ExactRows = selected.ToArray()
        };
    }

    private static StoredPredicate? ReadFilter(CommandAst command, CancellationToken token)
    {
        if (ReadFilterBody(command) is { } body) return ReadBoolean(body, token, 0);

        var elements = command.CommandElements;
        if (elements.Count is < 3 or > 7) return null;
        var positionalValues = new Queue<ExpressionAst>(2);
        ExpressionAst? property = null;
        ExpressionAst? value = null;
        FilterComparison? comparison = null;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst flag)
            {
                if (elements[index] is not ExpressionAst item || positionalValues.Count == 2) return null;
                positionalValues.Enqueue(item);
                continue;
            }
            if (Names.Equals(flag.ParameterName, "Property") || Names.Equals(flag.ParameterName, "Value"))
            {
                var argument = flag.Argument ?? (++index < elements.Count ? elements[index] as ExpressionAst : null);
                ref var slot = ref (Names.Equals(flag.ParameterName, "Property") ? ref property : ref value);
                if (argument is null || slot is not null) return null;
                slot = argument;
            }
            else
            {
                if (comparison is not null || flag.Argument is not null || ReadComparison(flag.ParameterName) is not { } operation)
                    return null;
                comparison = operation;
            }
        }
        if (property is null) positionalValues.TryDequeue(out property);
        if (value is null) positionalValues.TryDequeue(out value);
        if (positionalValues.Count != 0 || comparison is not { } test || property is not StringConstantExpressionAst name ||
            !IsFilterProperty(name.Value) || value is null || ReadFilterScalar(value, token) is not { } scalar)
            return null;
        return row => CompareFilterValues(FindStoredField(row, name.Value)?.Value, scalar, test);
    }

    private static ExpressionAst? ReadFilterBody(CommandAst command)
    {
        var script = command.CommandElements switch
        {
            [_, ScriptBlockExpressionAst positional] => positional,
            [_, CommandParameterAst { Argument: ScriptBlockExpressionAst inline } flag]
                when Names.Equals(flag.ParameterName, "FilterScript") => inline,
            [_, CommandParameterAst { Argument: null } flag, ScriptBlockExpressionAst named]
                when Names.Equals(flag.ParameterName, "FilterScript") => named,
            _ => null
        };
        return script is null ? null : CalculatedPipelineCompletion.ReadSingleCallbackExpression(script);
    }

    private static bool IsStoredRowFilter(CommandAst command) => ReadFilter(command, CancellationToken.None) is not null ||
        ReadFilterBody(command) is { } body && CalculatedPipelineCompletion.IsPassiveCollectionCallback(body);

    private static StoredPredicate? ReadBoolean(ExpressionAst expression, CancellationToken token, int depth)
    {
        if (depth >= 8) return null;
        if (expression is ParenExpressionAst { Pipeline: PipelineAst { Background: false,
            PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var inner }] } })
            return ReadBoolean(inner, token, depth + 1);
        if (expression is UnaryExpressionAst { TokenKind: TokenKind.Not or TokenKind.Exclaim } unary)
            return ReadBoolean(unary.Child, token, depth + 1) is { } nested ? row => !nested(row) : null;
        if (expression is not BinaryExpressionAst binary) return null;
        if (binary.Operator is TokenKind.And or TokenKind.Or)
        {
            if (ReadBoolean(binary.Left, token, depth + 1) is not { } first ||
                ReadBoolean(binary.Right, token, depth + 1) is not { } last) return null;
            // Only a proven left operand permits PowerShell's short-circuit rule.
            var shortCircuit = binary.Operator == TokenKind.Or;
            return row => first(row) is not { } left ? null : left == shortCircuit ? shortCircuit : last(row);
        }
        if (ReadComparison(binary.Operator.ToString()) is not { } op ||
            ReadFilterPath(binary.Left) is not { } path ||
            ReadFilterScalar(binary.Right, token) is not { } right)
            return null;

        return row =>
        {
            SourceRecordOutput.Value? current = row;
            foreach (var member in path)
                if (current is SourceRecordOutput.Fields { IsDictionary: false } fields)
                    current = FindStoredField(fields, member)?.Value;
                else return null;
            return CompareFilterValues(current, right, op);
        };
    }

    private static IReadOnlyList<string>? ReadFilterPath(ExpressionAst expression)
    {
        var names = new Stack<string>();
        while (expression is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst name } member &&
               member is not InvokeMemberExpressionAst)
        {
            if (names.Count == 6 || !IsFilterProperty(name.Value)) return null;
            names.Push(name.Value);
            expression = member.Expression;
        }
        return names.Count != 0 && expression is VariableExpressionAst variable && SourceRecordOutput.IsPipelineItem(variable)
            ? names.ToArray() : null;
    }

    private static bool IsFilterProperty(string name) => SourceRecordOutput.IsStoredFieldName(name) &&
        !WildcardPattern.ContainsWildcardCharacters(name) && !name.Contains('`');

    private static SourceRecordOutput.Value? ReadFilterScalar(ExpressionAst expression, CancellationToken token) =>
        SourceRecordOutput.ReadStoredLiteral(expression, token) is
            (SourceRecordOutput.LiteralText or SourceRecordOutput.LiteralInteger) and var scalar ? scalar : null;

    private static FilterComparison? ReadComparison(string token)
    {
        var name = token.ToUpperInvariant();
        var sensitive = name.Length == 3 && name[0] == 'C';
        if (name.Length == 3 && name[0] is 'C' or 'I') name = name[1..];
        return name switch
        {
            "EQ" => new(FilterOperator.Equal, sensitive),
            "NE" => new(FilterOperator.NotEqual, sensitive),
            "LT" => new(FilterOperator.Less, sensitive),
            "LE" => new(FilterOperator.LessOrEqual, sensitive),
            "GT" => new(FilterOperator.Greater, sensitive),
            "GE" => new(FilterOperator.GreaterOrEqual, sensitive),
            _ => null
        };
    }

    private static bool? CompareFilterValues(SourceRecordOutput.Value? left, SourceRecordOutput.Value right, FilterComparison comparison)
    {
        int? order = (left, right) switch
        {
            (SourceRecordOutput.LiteralInteger first, SourceRecordOutput.LiteralInteger last) when first.IsInt64 == last.IsInt64 =>
                first.Number.CompareTo(last.Number),
            (SourceRecordOutput.LiteralText first, SourceRecordOutput.LiteralText last) =>
                CultureInfo.InvariantCulture.CompareInfo.Compare(first.Text, last.Text,
                    comparison.CaseSensitive ? CompareOptions.None : CompareOptions.IgnoreCase),
            _ => null
        };
        if (order is not { } sign) return null;
        return comparison.Operator switch
        {
            FilterOperator.Equal => sign == 0,
            FilterOperator.NotEqual => sign != 0,
            FilterOperator.Less => sign < 0,
            FilterOperator.LessOrEqual => sign <= 0,
            FilterOperator.Greater => sign > 0,
            FilterOperator.GreaterOrEqual => sign >= 0,
            _ => null
        };
    }

    private readonly record struct FilterComparison(FilterOperator Operator, bool CaseSensitive);
    private enum FilterOperator { Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual }
}
