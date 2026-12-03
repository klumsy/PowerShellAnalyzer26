using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IParagraphExecutionService
{
    Task<ParagraphResolution> ResolveAsync(string source, int caretLine, ScriptParagraphLayout? currentLayout,
        CancellationToken cancellationToken = default);

    Task<ScriptSelectionRange?> SelectAsync(string source, int caretLine, ScriptParagraphLayout? currentLayout,
        CancellationToken cancellationToken = default) => Task.FromResult<ScriptSelectionRange?>(null);
}
