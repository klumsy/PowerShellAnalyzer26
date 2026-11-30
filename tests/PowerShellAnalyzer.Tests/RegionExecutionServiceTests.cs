using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RegionExecutionServiceTests
{
    [Fact]
    public async Task ExtractsExactNestedRegionsWithoutChangingLineEndings()
    {
        var service = new RegionExecutionService();
        const string nested = "#region @2 inner\r\n'beta'\r\n#endregion";
        const string outer = "#ReGiOn  @1 outer\r\n'alpha'\r\n  " + nested + "\r\n'gamma'\r\n#endregion";
        const string source = "#region @10 other\r\n'wrong'\r\n#endregion\r\n" + outer +
            "\r\n#region @1 duplicate\r\n'late'\r\n#endregion";
        var token = TestContext.Current.CancellationToken;
        var parsed = await new PowerShellScriptParseService().ParseAsync(source, token);

        var first = Assert.IsType<RegionMatch>(
            (await service.ResolveAsync(source, 1, parsed.Folds, token)).Match);
        Assert.Equal(outer, first.ScriptText);
        Assert.Equal(source.IndexOf(outer, StringComparison.Ordinal), first.StartOffset);
        Assert.Equal(outer, source[first.StartOffset..first.EndOffset]);
        Assert.Equal(nested, (await service.ResolveAsync(source, 2, null, token)).Match?.ScriptText);
    }

    [Fact]
    public async Task UnpairedRegionDoesNotRunAndDiscoverySensitiveSourceNeedsAnExistingOutline()
    {
        var service = new RegionExecutionService();
        var token = TestContext.Current.CancellationToken;
        var unmatched = await service.ResolveAsync("#region @1\n'no closing directive'", 1, null, token);
        Assert.False(unmatched.NeedsParse);
        Assert.Null(unmatched.Match);

        const string region = "#region @1\n'ok'\n#endregion";
        const string source = "#requires -Version 7\n" + region;
        var guarded = await service.ResolveAsync(source, 1, null, token);
        Assert.True(guarded.NeedsParse);
        Assert.Null(guarded.Match);
        var parsed = await new PowerShellScriptParseService().ParseAsync(source, token);
        Assert.Equal(region, (await service.ResolveAsync(source, 1, parsed.Folds, token)).Match?.ScriptText);
    }
}
