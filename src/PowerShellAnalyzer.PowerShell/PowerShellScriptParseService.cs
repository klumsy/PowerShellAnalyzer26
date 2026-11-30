using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed class PowerShellScriptParseService : IScriptParseService
{
    public Task<IReadOnlyList<ParseIssue>> ParseAsync(string scriptText, CancellationToken cancellationToken = default) =>
        ParseOnWorkerAsync(scriptText, cancellationToken);

    internal static Task<IReadOnlyList<ParseIssue>> ParseOnWorkerAsync(string scriptText, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<ParseIssue>>(() =>
        {
            Parser.ParseInput(scriptText, out _, out var errors);
            cancellationToken.ThrowIfCancellationRequested();

            return errors.Select(error => new ParseIssue(
                error.Message,
                error.Extent.StartLineNumber,
                error.Extent.StartColumnNumber,
                error.Extent.Text,
                error.Extent.StartOffset,
                error.Extent.EndOffset)).ToArray();
        }, cancellationToken);
}
