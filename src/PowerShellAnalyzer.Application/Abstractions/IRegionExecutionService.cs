using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IRegionExecutionService
{
    Task<RegionResolution> ResolveAsync(string scriptText, int hotkeyNumber,
        IReadOnlyList<ScriptFold>? currentFolds, CancellationToken cancellationToken = default);
}
