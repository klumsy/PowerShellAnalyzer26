using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class PausedEditorMemberSlice
{
    private PausedEditorMemberSlice(VariableExpressionAst receiver, IScriptExtent member)
    {
        ReceiverName = receiver.VariablePath.UserPath;
        ReceiverStart = receiver.Extent.StartOffset;
        MemberStart = member.StartOffset;
        MemberEnd = member.EndOffset;
    }

    internal string ReceiverName { get; }
    internal int ReceiverStart { get; }
    internal int MemberStart { get; }
    internal int MemberEnd { get; }

    internal static PausedEditorMemberSlice? TryCreate(string source, int caret, int line, int column)
    {
        if ((uint)caret > (uint)source.Length || line < 1 || column < 1 ||
            source.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            CommandSignatureContext.ParseWithoutDiscovery(source, out _, out var errors) is not { } script || errors.Length != 0)
        {
            return null;
        }

        foreach (var node in script.FindAll(ast => ast is MemberExpressionAst &&
            ast.Extent.StartOffset < caret && caret <= ast.Extent.EndOffset, searchNestedScriptBlocks: true))
        {
            if (node is not MemberExpressionAst
                {
                    Static: false, NullConditional: false,
                    Expression: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } receiver,
                    Member: StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } member
                } || caret < member.Extent.StartOffset || caret > member.Extent.EndOffset ||
                GetStatement(node) is not { StartLineNumber: var startLine, StartColumnNumber: var startColumn } ||
                startLine != line || startColumn != column)
            {
                continue;
            }

            // Require the exact literal spelling, with no trivia between the receiver, dot and member.
            var name = receiver.VariablePath.UserPath.AsSpan();
            var variableText = receiver.Extent.Text.AsSpan();
            var memberText = member.Extent.Text.AsSpan();
            if (CommandSignatureContext.IsBareName(name) && variableText[0] == '$' && variableText[1..].SequenceEqual(name) &&
                member.Extent.StartOffset == receiver.Extent.EndOffset + 1 && source[receiver.Extent.EndOffset] == '.' &&
                CommandSignatureContext.IsBareName(memberText) && memberText.SequenceEqual(member.Value))
            {
                return new PausedEditorMemberSlice(receiver, member.Extent);
            }
        }

        return null;
    }

    private static IScriptExtent? GetStatement(Ast member)
    {
        // Only accept direct expressions or arguments at the first pipeline element. An enclosing
        // assignment is the statement for its RHS, but a different pipeline element is not its start.
        if (member.Parent is not CommandBaseAst command ||
            command is CommandAst invocation && ReferenceEquals(invocation.CommandElements[0], member))
        {
            return null;
        }

        StatementAst statement = command;
        if (statement.Parent is PipelineAst pipeline)
        {
            if (!ReferenceEquals(pipeline.PipelineElements[0], command))
            {
                return null;
            }
            statement = pipeline;
        }
        if (statement.Parent is AssignmentStatementAst assignment && ReferenceEquals(assignment.Right, statement))
        {
            statement = assignment;
        }

        return statement.Parent is NamedBlockAst or StatementBlockAst ? statement.Extent : null;
    }
}
