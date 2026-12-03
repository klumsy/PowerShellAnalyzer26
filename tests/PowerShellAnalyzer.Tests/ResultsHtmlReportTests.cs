using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsHtmlReportTests
{
    [Fact]
    public void EncodesEveryDisplayFieldAndKeepsDistinctGroupsWithTheSameLabel()
    {
        const string cell = "<img src=x onerror=alert(1)> & literal";
        var row = new ResultTableRow(new NeverFormat(), new Dictionary<string, string>
        {
            ["<Column>"] = cell,
            ["Hidden"] = "not in the report"
        }, 0);
        var report = Assert.IsType<ResultsHtmlReport>(ResultsHtmlReport.Build("<Scope>", 2, ["<Column>"],
            [(1, "<Group>", row), (2, "<Group>", row)], TestContext.Current.CancellationToken));

        Assert.Equal("2 of 2 rows", report.Coverage);
        Assert.Contains("&lt;Scope&gt;", report.Document, StringComparison.Ordinal);
        Assert.Contains("&lt;Column&gt;", report.Document, StringComparison.Ordinal);
        Assert.Contains("&lt;Group&gt;", report.Document, StringComparison.Ordinal);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt; &amp; literal", report.Document, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", report.Document, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not in the report", report.Document, StringComparison.Ordinal);
        Assert.Contains("default-src 'none'", report.Document, StringComparison.Ordinal);
        var tables = report.Blocks.OfType<HtmlTableBlock>().ToArray();
        Assert.Equal(2, tables.Length);
        Assert.All(tables, table => Assert.Equal(cell, Assert.Single(Assert.Single(table.Rows))));
    }

    [Fact]
    public void StopsAtWholeRowsAndDisclosesLimits()
    {
        var columns = Enumerable.Range(1, 28).Select(index => $"C{index}").ToArray();
        var row = new ResultTableRow(null, columns.ToDictionary(key => key, key => key == "C1" ? new string('x', 600) : key), 0);
        var entries = Enumerable.Repeat((0, (string?)null, row), 1000);
        var report = Assert.IsType<ResultsHtmlReport>(ResultsHtmlReport.Build("Summary", 1000, columns, entries,
            TestContext.Current.CancellationToken));
        var table = Assert.Single(report.Blocks.OfType<HtmlTableBlock>());
        Assert.Equal(ResultsHtmlReport.RowLimit, table.Rows.Count);
        Assert.Equal(24, table.Headers.Count);
        Assert.All(table.Rows, cells => Assert.Equal(table.Headers.Count, cells.Count));
        Assert.Equal("256 of 1,000 rows", report.Coverage);
        Assert.Contains("24 of 28 visible columns", report.Document, StringComparison.Ordinal);
        Assert.Contains("Long values or labels were shortened", report.Document, StringComparison.Ordinal);
        Assert.Equal(512, table.Rows[0][0].Length);
    }

    [Fact]
    public void ManyGroupsLimitTheNumberOfRenderedTablesAndReportActualCoverage()
    {
        var entries = Enumerable.Range(1, 120).Select(id => (id, (string?)"Same displayed group",
            new ResultTableRow(null, new Dictionary<string, string> { ["Value"] = id.ToString() }, id)));
        var report = Assert.IsType<ResultsHtmlReport>(ResultsHtmlReport.Build("Summary", 120, ["Value"], entries,
            TestContext.Current.CancellationToken));
        var tables = report.Blocks.OfType<HtmlTableBlock>().ToArray();
        Assert.Equal(48, tables.Length);
        Assert.Equal("48 of 120 rows", report.Coverage);
        Assert.Equal("48", Assert.Single(Assert.Single(tables[^1].Rows)));
    }

    private sealed class NeverFormat
    {
        public override string ToString() => throw new InvalidOperationException("A report must not read the pipeline object.");
    }
}
