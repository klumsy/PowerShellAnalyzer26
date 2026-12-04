using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RunnableRegionTests
{
    private readonly PowerShellScriptParseService _parser = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PreservesMixedDelimitersAndRecognizesOnlyActualRegionKeys()
    {
        const string before = "#region @1 Baseline\r\n'do not include'\r\n#endregion\n" +
            "$fake = @'\n#region @2 Literal\n'@\n" +
            "'outside' #region @2 Trailing comment\n";
        const string selected = "  #region Repeat sampling\r\n  Get-Item . |\n    Select-Object Name\r\n  #endregion\n";
        const string after = "'outside again'\n#region @3 Unfinished";
        var draft = before + selected + after;
        var analysis = await _parser.PlanRunnableRegionAsync(draft, new(before.Length, before.Length + selected.Length), Token);
        Assert.Equal(RunnableRegionStatus.Ready, analysis.Status);
        var plan = Assert.IsType<RunnableRegionPlan>(analysis.Plan);
        Assert.Equal(8, plan.FirstLine);
        Assert.Equal(11, plan.LastLine);
        Assert.Equal([1, 3], plan.UsedKeys);
        Assert.Null(plan.CreateEdit(1, ""));
        Assert.Null(plan.CreateEdit(2, "new\nline"));
        Assert.Null(plan.CreateEdit(2, new string('x', 81)));
        var edit = Assert.IsType<RunnableRegionEdit>(plan.CreateEdit(2, "  Inspect sample  "));
        Assert.True(await _parser.VerifyRunnableRegionAsync(draft, edit, Token));
        var updated = Apply(draft, edit);
        Assert.Equal(before + "  #region @2 Inspect sample\r\n" + selected + "  #endregion\r\n" + after, updated);
        var resolution = await new RegionExecutionService().ResolveAsync(updated, 2, null, Token);
        Assert.Equal("#region @2 Inspect sample\r\n" + selected + "  #endregion", resolution.Match?.ScriptText);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public async Task SelectionInsideFinalLineUsesLocalDelimiterWithoutAddingFinalNewline(string newline)
    {
        var header = "$report = 4" + newline;
        const string body = "'latest report'";
        var source = header + body;
        var plan = Assert.IsType<RunnableRegionPlan>((await _parser.PlanRunnableRegionAsync(source,
            new(header.Length + 2, header.Length + 5), Token)).Plan);
        Assert.Equal((2, 2), (plan.FirstLine, plan.LastLine));
        var edit = Assert.IsType<RunnableRegionEdit>(plan.CreateEdit(1, ""));
        Assert.True(await _parser.VerifyRunnableRegionAsync(source, edit, Token));
        Assert.Equal(header + "#region @1" + newline + body + newline + "#endregion", Apply(source, edit));
    }

    [Theory]
    [InlineData("function Invoke-Relay {\n    'inside'\n}\n", "    'inside'")]
    [InlineData("Get-Item . |\n  Select-Object Name\n", "  Select-Object Name")]
    [InlineData("$note = @'\ninside\n'@\n", "inside")]
    [InlineData("#region Group\n'line'\n#endregion\n", "#region Group\n'line'")]
    [InlineData("#region Group\n'line'\n#endregion\n", "'line'\n#endregion")]
    [InlineData("Write-Output `\n  'joined'\n", "  'joined'")]
    [InlineData("param([string]$Name)\n$Name\n", "param([string]$Name)")]
    [InlineData("using namespace System\n[DateTime]::Now\n", "using namespace System")]
    public async Task RefusesSectionsThatCannotRunIndependently(string source, string selected)
    {
        var start = source.IndexOf(selected, StringComparison.Ordinal);
        Assert.Equal(RunnableRegionStatus.InvalidSelection,
            (await _parser.PlanRunnableRegionAsync(source, new(start, start + selected.Length), Token)).Status);
    }

    [Fact]
    public async Task ARegionContainingAGenericTypeRunsWithoutWaitingForAnOutline()
    {
        const string source = "$map = [System.Collections.Generic.Dictionary[string,int]]::new()\n$map.Count";
        var plan = Assert.IsType<RunnableRegionPlan>((await _parser.PlanRunnableRegionAsync(source, new(0, source.Length), Token)).Plan);
        var edit = Assert.IsType<RunnableRegionEdit>(plan.CreateEdit(1, "Generic type"));
        Assert.True(await _parser.VerifyRunnableRegionAsync(source, edit, Token));
        var actual = await new RegionExecutionService().ResolveAsync(Apply(source, edit), 1, null, Token);
        Assert.False(actual.NeedsParse);
        Assert.Equal("#region @1 Generic type\n" + source + "\n#endregion", actual.Match?.ScriptText);
    }

    [Fact]
    public async Task DeclinesDependencyDiscoverySyntaxErrorsAndAllNineOccupiedKeys()
    {
        const string dependency = "using module './please-do-not-load.psm1'\n'work'\n";
        Assert.Equal(RunnableRegionStatus.UnsupportedSource, (await _parser.PlanRunnableRegionAsync(dependency,
            new(dependency.IndexOf("'work'", StringComparison.Ordinal), dependency.Length), Token)).Status);
        const string broken = "Get-Item .\nif (";
        Assert.Equal(RunnableRegionStatus.InvalidSyntax, (await _parser.PlanRunnableRegionAsync(broken, new(0, 10), Token)).Status);
        var filled = string.Join("", Enumerable.Range(1, 9).Select(i => $"#region @{i}\n{i}\n#endregion\n")) + "'work'";
        Assert.Equal(RunnableRegionStatus.NoFreeKeys, (await _parser.PlanRunnableRegionAsync(filled,
            new(filled.Length - 6, filled.Length), Token)).Status);
    }

    private static string Apply(string draft, RunnableRegionEdit edit) =>
        draft.Insert(edit.End, edit.Closing).Insert(edit.Start, edit.Opening);
}
