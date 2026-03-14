using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IRegionExecutionService
{
    IReadOnlyList<RegionMatch> GetRegions(string scriptText);

    RegionMatch? TryGetRegion(string scriptText, int hotkeyNumber);
}
