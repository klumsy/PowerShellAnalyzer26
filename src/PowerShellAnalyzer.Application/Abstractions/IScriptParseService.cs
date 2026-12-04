using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IScriptParseService
{
    Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken = default);
    async Task<ScriptParseResult?> ParseEditorSourceAsync(string scriptText, CancellationToken cancellationToken = default) =>
        await ParseAsync(scriptText, cancellationToken).ConfigureAwait(false);
    Task<ScriptParseResult?> ParseWorkspaceSourceAsync(string scriptText, CancellationToken cancellationToken = default) =>
        Task.FromResult<ScriptParseResult?>(null);
    Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int caretOffset, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ScriptSelectionRange>> GetSelectionExpansionAsync(string source, ScriptSelectionRange seed,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ScriptSelectionRange>>([]);
    Task<ScriptFormatResult> FormatEditorSourceAsync(string source, ScriptFormatSelection? selection,
        CancellationToken cancellationToken = default) => Task.FromResult(new ScriptFormatResult(ScriptFormatStatus.UnsupportedSource, []));
    Task<RunnableRegionAnalysis> PlanRunnableRegionAsync(string source, ScriptSelectionRange selection,
        CancellationToken cancellationToken = default) => Task.FromResult(new RunnableRegionAnalysis(RunnableRegionStatus.UnsupportedSource));
    Task<bool> VerifyRunnableRegionAsync(string source, RunnableRegionEdit edit,
        CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<IDebugSelectionPlan?> PrepareDebugSelectionAsync(string source, string path, int offset, int length,
        CancellationToken cancellationToken = default) => Task.FromResult<IDebugSelectionPlan?>(null);
}
