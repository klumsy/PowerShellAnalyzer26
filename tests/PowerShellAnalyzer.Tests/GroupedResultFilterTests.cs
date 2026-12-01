using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedResultFilterTests
{
    [Fact]
    public void AllTermsMatchCapturedCellsAndReplacedRowsGetRechecked()
    {
        var token = TestContext.Current.CancellationToken;
        var north = Row(0, "North", "Warning");
        var south = Row(1, "South", "Warning");
        var table = new ResultTableProjection(["Name", "Status"], [north, south]);
        var match = GroupedResultFilter.Create("north warning", table, token);
        Assert.Same(north, Assert.Single(match.Match(table)));

        var updated = Row(0, "North", "Ready");
        Assert.Empty(match.Match(table with { Rows = [updated, south] }));
        Assert.Same(north, Assert.Single(match.Match(table)));
    }

    private static ResultTableRow Row(int index, string name, string status) =>
        new(new object(), new Dictionary<string, string> { ["Name"] = name, ["Status"] = status }, index);
}
