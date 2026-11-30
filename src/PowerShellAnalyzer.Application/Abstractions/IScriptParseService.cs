using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IScriptParseService
{
    Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken = default);
}
