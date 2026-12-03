using System.Management.Automation;
using Avalonia.Controls;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedResultOrderTests
{
    [Fact]
    public void RanksSiblingGroupsByExactTotalsInsteadOfRoundedOrTextValues()
    {
        var token = TestContext.Current.CancellationToken;
        var table = new ResultTableProjectionService().Project([
            Row("Alpine", "Archive", 9007199254740992L), Row("Bay", "Survey", 9007199254740993L),
            Row("Delta", "Survey", "9007199254740999"), Row("Estuary", "Archive", double.PositiveInfinity)]);
        var input = new GroupedResultLayoutInput(table, [new("Team")], ["Zone"], null, "Zone",
            new(ResultGroupOrderKind.Sum, true, "Score"));
        var layout = new GroupedResultLayoutBuilder().Build(input, token);
        Assert.Equal(["Bay", "Alpine", "Delta", "Estuary"], layout.Groups.Select(group => group.Name));
        Assert.Equal("9007199254740993", layout.Nodes[0].GetCell("Score", "Zone"));
        Assert.Equal("", layout.Nodes[2].GetCell("Score", "Zone"));
        Assert.Contains("no captured number", layout.Nodes[2].Label);
        Assert.Equal(new IndexPath(0, 0), layout.OutputPaths[1]);

        var reverse = new GroupedResultLayoutBuilder().Build(input with { GroupOrder = input.GroupOrder! with { Descending = false } }, token);
        Assert.Equal(["Alpine", "Bay", "Delta", "Estuary"], reverse.Groups.Select(group => group.Name));
    }

    [Fact]
    public void CountsAndAveragesUseFilteredRowsAtEveryLevelWithoutChangingLeafSort()
    {
        var token = TestContext.Current.CancellationToken;
        var table = new ResultTableProjectionService().Project([
            Row("Alpine", "Archive", 20, "Live", "A1"), Row("Alpine", "Archive", 2, "Live", "A2"),
            Row("Alpine", "Survey", 14, "Live", "A3"), Row("Bay", "Archive", 200, "Retired", "B1"),
            Row("Bay", "Survey", 8, "Live", "B2"), Row("Bay", "Survey", 7, "Live", "B3"),
            Row("Bay", "Survey", "100", "Live", "B4"), Row("Bay", "Survey", 6, "Live", "B5")]);
        var input = new GroupedResultLayoutInput(table, [new("Name", Descending: true)], ["Zone", "Team"],
            GroupedResultFilter.Create("Live", table, token), "Zone", new(ResultGroupOrderKind.Average, true, "Score"));
        var builder = new GroupedResultLayoutBuilder();
        var average = builder.Build(input, token);
        Assert.Equal(["Alpine", "Bay"], average.Groups.Select(group => group.Name));
        Assert.Equal(["Survey", "Archive"], average.Nodes[0].Children.Select(node => node.GroupKey));
        Assert.Equal("12", average.Nodes[0].GroupMeasureText);
        Assert.Equal("7", average.Nodes[1].GroupMeasureText);
        Assert.Equal(["B5", "B4", "B3", "B2"], average.Nodes[1].Children.Single().Children.Select(node => node.Row!["Name"]));

        var count = builder.Build(input with { GroupOrder = new(ResultGroupOrderKind.RowCount, true, null) }, token);
        Assert.Equal(["Bay", "Alpine"], count.Groups.Select(group => group.Name));
        Assert.Equal(["Archive", "Survey"], count.Nodes[1].Children.Select(node => node.GroupKey));
        Assert.DoesNotContain(count.Rows, row => row["State"] == "Retired");
    }

    private static PSObject Row(string zone, string team, object score, string state = "Live", string name = "Reading")
    {
        var row = new PSObject();
        row.Properties.Add(new PSNoteProperty("Zone", zone));
        row.Properties.Add(new PSNoteProperty("Team", team));
        row.Properties.Add(new PSNoteProperty("Score", score));
        row.Properties.Add(new PSNoteProperty("State", state));
        row.Properties.Add(new PSNoteProperty("Name", name));
        return row;
    }
}
