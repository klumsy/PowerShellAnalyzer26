using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private static Shape.Record? ApplyRecordSelection(Shape.Record input, CalculatedPipelineCompletion.SelectArguments arguments)
    {
        var limit = arguments.Rows.Maximum(input.MaxRecords);
        if (limit == 0) return null;
        input = input with { MaxRecords = limit };
        if (input.ExactRows is { } exact && arguments.Rows.ChangesMembership)
        {
            var rows = arguments.Rows.SelectIndexes(exact.Count).Select(index => exact[index]).ToArray();
            if (CommonFields(rows) is not { } fields) return null;
            input = input with { Fields = fields, MaxRecords = rows.Length, ExactRows = arguments.Rows.Unique ? null : rows };
        }
        if (arguments is { Properties: null, Exclude: null, Expand: null })
            return input;
        limit = input.MaxRecords;

        // Selecting properties with -ExpandProperty decorates the source object.
        // Only an unambiguous, unmodified expansion carries a record proof.
        if (arguments.Expand is { } expand)
        {
            if (arguments is not { Properties: null, Exclude: null } ||
                expand is not StringConstantExpressionAst literal || FindStoredField(input.Fields, literal.Value) is not { } member)
                return null;
            return member.Value switch
            {
                SourceRecordOutput.Fields fields => new(fields, limit),
                SourceRecordOutput.GroupMembers group => new(group.Element, group.MaxRecords),
                SourceRecordOutput.Items sequence => ExpandItems(sequence, limit),
                _ => null
            };
        }

        if (input.ExactRows is { Count: <= 128 } selectedRows)
        {
            var rows = new List<SourceRecordOutput.Fields>(selectedRows.Count);
            foreach (var row in selectedRows)
            {
                if (ProjectSelectedFields(row, arguments) is not { } projection) return null;
                rows.Add(projection);
            }
            return CommonFields(rows) is { } fields ? new(fields, limit) { ExactRows = rows } : null;
        }
        return ProjectSelectedFields(input.Fields, arguments) is { Members.Count: > 0 } projected ? new(projected, limit) : null;
    }

    private static SourceRecordOutput.Fields? CommonFields(IReadOnlyList<SourceRecordOutput.Fields> rows)
    {
        if (rows.Count == 0) return null;
        var common = rows[0];
        for (var i = 1; i < rows.Count; i++)
        {
            if (SourceRecordOutput.Common(common, rows[i]) is not SourceRecordOutput.Fields fields) return null;
            common = fields;
        }
        return common;
    }

    private static SourceRecordOutput.Fields? ProjectSelectedFields(SourceRecordOutput.Fields input,
        CalculatedPipelineCompletion.SelectArguments arguments)
    {
        var projected = new Dictionary<string, SourceRecordOutput.Value>(Names);
        var exclusions = new List<WildcardPattern>();
        try
        {
            if (arguments.Exclude is { } exclude)
            {
                if (Selectors(exclude) is not { } patterns) return null;
                foreach (var pattern in patterns)
                {
                    if (pattern is not StringConstantExpressionAst literal || !SourceRecordOutput.IsStoredFieldName(literal.Value))
                        return null;
                    exclusions.Add(new(literal.Value, WildcardOptions.IgnoreCase));
                }
            }
            if (arguments.Properties is null)
            {
                foreach (var (field, value) in input.Members)
                    if (!IsExcluded(field)) projected.Add(field, value);
            }
            else if (Selectors(arguments.Properties) is { } selectors)
            {
                foreach (var selector in selectors)
                {
                    if (selector is StringConstantExpressionAst literal && SourceRecordOutput.IsStoredFieldName(literal.Value))
                    {
                        if (WildcardPattern.ContainsWildcardCharacters(literal.Value))
                        {
                            var pattern = new WildcardPattern(literal.Value, WildcardOptions.IgnoreCase);
                            foreach (var (field, value) in input.Members)
                                if (pattern.IsMatch(field) && !IsExcluded(field) && !projected.TryAdd(field, value))
                                    return null;
                        }
                        else
                        {
                            var field = FindStoredField(input, literal.Value);
                            var name = field?.Key ?? literal.Value;
                            if (!IsExcluded(name) && !projected.TryAdd(name, field?.Value ?? SourceRecordOutput.Unknown))
                                return null;
                        }
                    }
                    else if (selector is not HashtableAst table || exclusions.Count != 0 ||
                             CalculatedPipelineCompletion.ReadCalculatedSelector(table) is not { } calculated ||
                             !SourceRecordOutput.IsStoredFieldName(calculated.Name) ||
                             ReadCalculatedValue(input, calculated.Expression) is not { } value ||
                             !projected.TryAdd(calculated.Name, value))
                    {
                        return null;
                    }
                }
            }
            else return null;
        }
        catch (WildcardPatternException)
        {
            return null;
        }
        return new(projected);

        bool IsExcluded(string name) => exclusions.Any(pattern => pattern.IsMatch(name));
    }

    private static IReadOnlyList<ExpressionAst>? Selectors(ExpressionAst value) => value switch
    {
        ArrayLiteralAst { Elements.Count: > 0 and <= 128 } array => array.Elements,
        ArrayLiteralAst => null,
        _ => [value]
    };

    private static KeyValuePair<string, SourceRecordOutput.Value>? FindStoredField(SourceRecordOutput.Fields fields, string name)
    {
        if (WildcardPattern.ContainsWildcardCharacters(name) || name.Contains('`')) return null;
        // String selectors look up PS properties, even for a case-sensitive JSON dictionary.
        foreach (var field in fields.Members)
            if (Names.Equals(field.Key, name))
                return field;
        return null;
    }

    private static Shape.Record? ExpandItems(SourceRecordOutput.Items sequence, int sources)
    {
        SourceRecordOutput.Fields? common = null;
        foreach (var item in sequence.Elements)
        {
            if (item is not SourceRecordOutput.Fields fields) return null;
            common = common is null ? fields : SourceRecordOutput.Common(common, fields) as SourceRecordOutput.Fields;
            if (common is not { Members.Count: > 0 }) return null;
        }
        return common is null ? null : new(common, (int)Math.Min(int.MaxValue, (long)sources * sequence.Elements.Count));
    }

    private static SourceRecordOutput.Value? ReadCalculatedValue(SourceRecordOutput.Fields input, ExpressionAst expression)
    {
        if (expression is StringConstantExpressionAst name) return FindStoredField(input, name.Value)?.Value;
        if (expression is not ScriptBlockExpressionAst { ScriptBlock: { ParamBlock: null, Attributes.Count: 0,
            BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null, CleanBlock: null, UsingStatements.Count: 0,
            EndBlock: { Unnamed: true, Traps: null or { Count: 0 }, Statements: [PipelineAst { Background: false,
                PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: var body }] }] } } })
            return null;
        var value = Read(body, 0);
        // Scriptblock output may enumerate/unwrap collections. A literal property selector retains them.
        return value is SourceRecordOutput.Items or SourceRecordOutput.GroupMembers ? SourceRecordOutput.Unknown : value;

        SourceRecordOutput.Value? Read(ExpressionAst node, int depth)
        {
            if (depth >= 12) return null;
            return node switch
            {
                ConstantExpressionAst => SourceRecordOutput.Unknown,
                VariableExpressionAst variable when SourceRecordOutput.IsPipelineItem(variable) => input,
                MemberExpressionAst { Static: false, Member: StringConstantExpressionAst property } member
                    when member is not InvokeMemberExpressionAst && Read(member.Expression, depth + 1) is SourceRecordOutput.Fields fields
                    => fields.Members.GetValueOrDefault(property.Value),
                IndexExpressionAst { Index: StringConstantExpressionAst key } index =>
                    ResolvePathStep(Read(index.Target, depth + 1), new(key.Value, true)),
                IndexExpressionAst { Index: ConstantExpressionAst { Value: int and >= 0 and var offset } } index =>
                    ResolvePathStep(Read(index.Target, depth + 1), new(null, true, offset)),
                _ => null
            };
        }
    }
}
