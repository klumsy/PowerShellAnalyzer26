using System.Management.Automation.Language;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SwitchRecordFlowTests
{
    private const string Row = "[pscustomobject]@{ Reading = 1 }";

    [Theory]
    [InlineData("switch ('Ridge') { 'Ridge' { @row; break; 'unreachable' } default { @row } }; @row", 2)]
    [InlineData("switch -Exact ('X') { 'X' { @row } 'X' { @row } default { @row; @row; @row } }", 3)]
    [InlineData("switch -CaseSensitive (('Ridge','Harbor')) { { $_ -eq 'Ridge' } { @row; continue } default { @row } }; @row", 3)]
    [InlineData("switch -Wildcard (@('A','B')) { '*' { @row } 'B' { return @row } }; @row", 3)]
    [InlineData("switch ('A') { 'A' { return @row } default { return @row } }; 'unreachable'", 1)]
    [InlineData("switch ('A') { 'A' { if ($mode) { @row; break }; @row; @row } default { continue } }; @row", 3)]
    [InlineData("switch ('A') { 'A' { switch ('B') { 'B' { @row; break } }; @row }; default { return } }; @row", 3)]
    [InlineData("switch ($unbounded) { 'A' { @row } default { continue } }; @row", int.MaxValue)]
    [InlineData("switch ($unbounded) { 'A' { @row; break } default { continue } }; @row", 2)]
    [InlineData("switch (@()) { 'A' { 'unreachable' } }; @row", 1)]
    public void BoundsRecordCountsAcrossMatchesSwitchExitsAndFunctionReturns(string script, int maximum)
    {
        var output = Assert.IsType<SourceRecordOutput.Output>(Read(script));
        Assert.Equal(maximum, output.MaxRecords);
        Assert.Equal("Reading", Assert.Single(output.Record.Members).Key);
        Assert.Null(output.ExactRows);
    }

    [Theory]
    [InlineData("switch -File 'sample.txt' { default { @row } }")]
    [InlineData(":scan switch ($mode) { 'A' { @row; break scan }; default { @row } }")]
    [InlineData("switch (Get-ReadingMode) { default { @row } }")]
    [InlineData("switch ($mode) { $dynamic { @row } }")]
    [InlineData("switch ($mode) { { Test-Path sample.txt } { @row } }")]
    [InlineData("switch ($mode) { default { trap { continue }; @row } }")]
    [InlineData("switch ($mode) { 'A' { @row }; default { Write-Output 'other output' } }")]
    [InlineData("switch ($mode) { 'A' { @row }; default { [pscustomobject]@{ Unrelated = 1 } } }")]
    public void DoesNotInventAResultShapeForDynamicInputsOrUnprovenBranches(string script) =>
        Assert.Null(Read(script));

    private static SourceRecordOutput.Output? Read(string script)
    {
        var body = Parser.ParseInput(script.Replace("@row", Row, StringComparison.Ordinal), out _, out var errors);
        Assert.Empty(errors);
        return SourceRecordOutput.Read(body, TestContext.Current.CancellationToken);
    }
}
