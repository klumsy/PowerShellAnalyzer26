using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<StatementBreakpointPosition?> ResolveStatementBreakpointAsync(string source, int line, int caretOffset,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ResolveStatementBreakpoint(source, line, caretOffset, cancellationToken), cancellationToken);

    private static StatementBreakpointPosition? ResolveStatementBreakpoint(string source, int line, int caretOffset,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var syntax = PowerShellScriptParseService.MaskWorkspaceModulePreamble(source);
        if (line <= 0 || caretOffset < 0 || caretOffset > source.Length ||
            syntax.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            CommandSignatureContext.ParseWithoutDiscovery(syntax, out var tokens, out var errors) is not { } script ||
            errors.Length != 0)
            return null;

        var statement = script.FindAll(node => node is PipelineAst or AssignmentStatementAst &&
                node.Parent is NamedBlockAst or StatementBlockAst && node.Extent.StartLineNumber == line &&
                node.Extent.StartOffset <= caretOffset && caretOffset <= node.Extent.EndOffset, true)
            .MinBy(node => node.Extent.EndOffset - node.Extent.StartOffset);
        if (statement is null) return null;

        var extent = statement.Extent;
        var first = tokens.FirstOrDefault(candidate => candidate.Extent.StartOffset == extent.StartOffset);
        var markerLength = first is not null && first.Extent.EndLineNumber == line
            ? Math.Clamp(first.Extent.EndOffset - extent.StartOffset, 1, 32) : 1;
        return new(line, extent.StartColumnNumber, markerLength);
    }
}
