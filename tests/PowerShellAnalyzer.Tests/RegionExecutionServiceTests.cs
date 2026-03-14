using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class RegionExecutionServiceTests
{
    [Fact]
    public void ExtractsHotkeyRegionsFromNestedPowerShellRegionBlocks()
    {
        var script = """
            #region @1
            Write-Output 'alpha'
            #endregion
            #region @2
            Write-Output 'beta'
            #endregion
            """;

        var service = new RegionExecutionService();

        var regions = service.GetRegions(script);

        Assert.Equal(2, regions.Count);
        Assert.Equal(1, regions[0].HotkeyNumber);
        Assert.Contains("Write-Output 'alpha'", regions[0].ScriptText, StringComparison.Ordinal);
        Assert.Contains("Write-Output 'beta'", service.TryGetRegion(script, 2)!.ScriptText, StringComparison.Ordinal);
    }
}
