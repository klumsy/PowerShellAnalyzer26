using System.Management.Automation;
using System.Numerics;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class CapturedResultStatisticsTests
{
    [Fact]
    public void MergesBranchesExactlyAndDoesNotParseUnavailableCells()
    {
        var source = new ResultTableProjectionService();
        var deferred = new PSObject();
        deferred.Properties.Add(new PSScriptProperty("Reading", ScriptBlock.Create("throw 'must not run'")));
        var left = Capture(source, 9007199254740993L, 0.125m, "99", null, double.NaN);
        var right = Capture(source, -9007199254740992L, 0.375m, double.PositiveInfinity, double.NegativeInfinity);
        var row = Assert.Single(source.Project([deferred]).Rows);
        left.Add(row, "Reading");
        left.Merge(right);

        var result = left.Summarize();
        Assert.Equal((10, 4), (result.Rows, result.Numbers));
        Assert.Equal("1.5", Exact(result.Sum));
        Assert.Equal("0.375", Exact(result.Average));
        Assert.Equal("-9007199254740992", Exact(result.Minimum));
        Assert.Equal("9007199254740993", Exact(result.Maximum));
        Assert.Empty(row.CapturedNumericColumns);
    }

    [Fact]
    public void IncludesNumbersOutsideChartRangeAndDistinguishesEmptyFromZero()
    {
        var source = new ResultTableProjectionService();
        var large = BigInteger.Pow(10, 450);
        var row = Assert.Single(source.Project([new { Reading = large }]).Rows);
        Assert.Null(row.GetCapturedChartNumber("Reading"));
        Assert.Equal(["Reading"], row.CapturedNumericColumns);
        var accumulator = new CapturedResultAccumulator();
        accumulator.Add(row, "Reading");
        Assert.Equal(large.ToString(), Exact(accumulator.Summarize().Sum));

        var missing = Capture(source, "0", null, double.NaN).Summarize();
        var zero = Capture(source, 0).Summarize();
        Assert.Equal((3, 0), (missing.Rows, missing.Numbers));
        Assert.Null(missing.Sum);
        Assert.Equal((1, 1), (zero.Rows, zero.Numbers));
        Assert.Equal("0", Exact(zero.Sum));
    }

    [Fact]
    public void MarksRoundedValuesAndKeepsSubnormalNumbersNonzero()
    {
        var source = new ResultTableProjectionService();
        Assert.Equal("\u22480.3", Capture(source, 0.1, 0.2).Summarize().Sum?.Display);
        Assert.Equal("\u22480.3333333333333333333333333333", Capture(source, 1, 0, 0).Summarize().Average?.Display);
        var tiny = Assert.IsType<ResultStatistic>(Capture(source, double.Epsilon).Summarize().Minimum);
        Assert.True(tiny.IsRounded);
        Assert.EndsWith("e-324", tiny.Text, StringComparison.Ordinal);
        Assert.StartsWith("4.94", tiny.Text, StringComparison.Ordinal);
        Assert.Equal("0.0000000000000000000000000001", Exact(Capture(source, 0.0000000000000000000000000001m).Summarize().Sum));
    }

    [Fact]
    public void CopiesCapturedSummaryAsCsvWithRoundingAndFormulaSafeLabels()
    {
        var source = new ResultTableProjectionService();
        using var writer = new StringWriter();
        ResultsCsvWriter.WriteSummary(writer, [("=North, Station", Capture(source, 1, 0, 0).Summarize())], "+Reading");
        Assert.Equal("Group,Rows,Column,Numbers,Sum,Average,Minimum,Maximum,Rounded\r\n" +
            "\"'=North, Station\",3,\"'+Reading\",3,1,0.3333333333333333333333333333,0,1,true\r\n", writer.ToString());
    }

    private static CapturedResultAccumulator Capture(ResultTableProjectionService source, params object?[] values)
    {
        var accumulator = new CapturedResultAccumulator();
        foreach (var row in source.Project(values.Select(value => new { Reading = value }).Cast<object?>().ToArray()).Rows)
            accumulator.Add(row, "Reading");
        return accumulator;
    }

    private static string Exact(ResultStatistic? number)
    {
        var captured = Assert.IsType<ResultStatistic>(number);
        Assert.False(captured.IsRounded);
        return captured.Text;
    }
}
