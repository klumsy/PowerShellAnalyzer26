using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IScriptParseService
{
    Task<IReadOnlyList<ParseIssue>> ParseAsync(string scriptText, CancellationToken cancellationToken = default);
}
