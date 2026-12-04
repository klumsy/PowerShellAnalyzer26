using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private static Shape.Record? ApplyForEachProjection(Shape.Record input, (ExpressionAst Access, bool IsMemberName) selector,
        CancellationToken token, bool parallel = false)
    {
        if (input.MaxRecords == 0) return null;
        if (input.ExactRows is { } exact)
        {
            const int maxExactProjectionRows = 256;
            var results = new List<SourceRecordOutput.Fields>();
            foreach (var row in exact)
            {
                token.ThrowIfCancellationRequested();
                // PowerShell emits a record (including a dictionary) as one object and unrolls an emitted array once.
                switch (Read(row))
                {
                    case SourceRecordOutput.Fields fields:
                        results.Add(fields);
                        break;
                    case SourceRecordOutput.Items items when items.Elements.Count <= maxExactProjectionRows - results.Count:
                        foreach (var value in items.Elements)
                        {
                            if (value is not SourceRecordOutput.Fields item) return null;
                            results.Add(item);
                        }
                        break;
                    default:
                        return null;
                }
                if (results.Count > maxExactProjectionRows) return null;
            }

            SourceRecordOutput.Fields? common = null;
            foreach (var output in results)
            {
                common = common is null ? output : SourceRecordOutput.Common(common, output) as SourceRecordOutput.Fields;
                if (common is null) return null;
            }
            // Parallel workers have the same input shape but do not emit results in input order.
            return common is null ? null : new(common, results.Count) { ExactRows = parallel ? null : results };
        }

        return Read(input.Fields) switch
        {
            SourceRecordOutput.Fields { Members.Count: > 0 } fields => new(fields, input.MaxRecords),
            SourceRecordOutput.Items sequence => ExpandItems(sequence, input.MaxRecords),
            SourceRecordOutput.GroupMembers group => new(group.Element, group.MaxRecords),
            _ => null
        };

        SourceRecordOutput.Value? Read(SourceRecordOutput.Fields row) => selector.IsMemberName
            ? SourceRecordOutput.ReadMember(row, ((StringConstantExpressionAst)selector.Access).Value)
            : ReadAccess(row, selector.Access, 0);
    }

    private static SourceRecordOutput.Value? ReadAccess(SourceRecordOutput.Fields row, ExpressionAst access, int depth)
    {
        if (depth >= 8) return null;
        return access switch
        {
            VariableExpressionAst variable when SourceRecordOutput.IsPipelineItem(variable) => row,
            MemberExpressionAst { Static: false, Member: StringConstantExpressionAst name } member
                when member is not InvokeMemberExpressionAst && SourceRecordOutput.IsStoredFieldName(name.Value) =>
                SourceRecordOutput.ReadMember(ReadAccess(row, member.Expression, depth + 1), name.Value),
            IndexExpressionAst { Index: StringConstantExpressionAst key } index
                when SourceRecordOutput.IsStoredFieldName(key.Value) =>
                SourceRecordOutput.ReadMember(ReadAccess(row, index.Target, depth + 1), key.Value, isIndex: true),
            IndexExpressionAst { Index: ConstantExpressionAst { Value: int and >= 0 and var offset } } index
                when ReadAccess(row, index.Target, depth + 1) is SourceRecordOutput.Items items =>
                SourceRecordOutput.ReadIndex(items, offset),
            _ => null
        };
    }
}
