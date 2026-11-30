using System.Management.Automation;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ChartProjectionServiceTests
{
    private readonly ChartProjectionService _service = new();

    [Fact]
    public void ProjectsScalarNumbersIntoBars()
    {
        var projection = _service.Project([1, 2, 3]);

        Assert.True(projection.HasData);
        Assert.Contains(ChartKind.Column, projection.SupportedKinds);
        Assert.Contains(ChartKind.Scatter, projection.SupportedKinds);
        var series = Assert.Single(projection.Series);
        Assert.Collection(
            series.Points,
            item => Assert.Equal(("1", 1d), (item.Label, item.Y)),
            item => Assert.Equal(("2", 2d), (item.Label, item.Y)),
            item => Assert.Equal(("3", 3d), (item.Label, item.Y)));
        Assert.Equal(6d, projection.Total);
        Assert.Equal(2d, projection.Average);
        Assert.Equal(1d, projection.Minimum);
        Assert.Equal(3d, projection.Maximum);
    }

    [Fact]
    public void ProjectsNamedNumericPropertiesIntoBars()
    {
        var values = new object[]
        {
            new { Name = "alpha", Count = 3 },
            new { Name = "beta", Value = 7.5 }
        };

        var projection = _service.Project(values);

        var countSeries = Assert.Single(projection.Series, series => series.Name == "Count");
        var valueSeries = Assert.Single(projection.Series, series => series.Name == "Value");
        Assert.Collection(
            countSeries.Points,
            item => Assert.Equal(("alpha", 3d), (item.Label, item.Y)));
        Assert.Collection(
            valueSeries.Points,
            item => Assert.Equal(("beta", 7.5d), (item.Label, item.Y)));
    }

    [Fact]
    public void ProjectsNotePropertiesWithoutEvaluatingScriptProperties()
    {
        var row = new PSObject();
        row.Properties.Add(new PSNoteProperty("Name", "alpha"));
        row.Properties.Add(new PSNoteProperty("Count", 7));
        row.Properties.Add(new PSScriptProperty("Unavailable", ScriptBlock.Create("throw 'must not execute'")));

        var series = Assert.Single(_service.Project([row]).Series);
        var point = Assert.Single(series.Points);
        Assert.Equal("Count", series.Name);
        Assert.Equal(("alpha", 7d), (point.Label, point.Y));
    }

    [Fact]
    public void ProjectsDictionaryEntriesUsingFirstNumericValue()
    {
        var value = new Dictionary<string, object?>
        {
            ["Name"] = "ignored",
            ["Total"] = 42
        };

        var projection = _service.Project([value]);

        var series = Assert.Single(projection.Series);
        var point = Assert.Single(series.Points);
        Assert.Equal("ignored", point.Label);
        Assert.Equal(42d, point.Y);
    }

    [Fact]
    public void SkipsNonNumericValues()
    {
        var projection = _service.Project(["alpha", new { Name = "beta", State = "Ready" }]);

        Assert.False(projection.HasData);
        Assert.Empty(projection.Series);
    }
}
