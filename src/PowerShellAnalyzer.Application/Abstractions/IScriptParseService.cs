using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IScriptParseService
{
    Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken = default);
    Task<ScriptParseResult?> ParseWorkspaceSourceAsync(string scriptText, CancellationToken cancellationToken = default) =>
        Task.FromResult<ScriptParseResult?>(null);
    Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int caretOffset, CancellationToken cancellationToken = default);
}
