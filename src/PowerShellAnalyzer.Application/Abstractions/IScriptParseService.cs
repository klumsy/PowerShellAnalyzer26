using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IScriptParseService
{
    Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken = default);
    Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int caretOffset, CancellationToken cancellationToken = default);
}
