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
    public void SourceOrdinalsAreNotCompressedBySkippedValuesOrSparseSeries()
    {
        var chart = _service.Project(["not plotted",
            new { Name = "Twin", Total = 42 }, "also not plotted", new { Name = "Twin", Rate = 19 }]);
        Assert.Equal(new[] { "Twin", "Twin" }, chart.CategoryLabels);
        Assert.Equal((1d, 1), chart.Series[0].Points.Select(point => (point.X, point.OutputIndex!.Value)).Single());
        Assert.Equal((2d, 3), chart.Series[1].Points.Select(point => (point.X, point.OutputIndex!.Value)).Single());
        Assert.Equal(1, Assert.Single(Assert.Single(_service.Project(["skip", 17]).Series).Points).OutputIndex);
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

    [Fact]
    public void CategoryIdentityUsesRowOrderNotTheLabelOrFirstSeries()
    {
        var chart = _service.Project([
            new { Name = "North", Id = 101, Built = 4, Moved = -2 },
            new { Name = "South", Moved = 8 },
            new { Name = "North", Built = 5, Moved = 0 }
        ]);

        Assert.False(chart.UsesScatterCoordinates);
        Assert.Equal(new[] { "North", "South", "North" }, chart.CategoryLabels);
        Assert.Equal(new[] { "Built", "Moved" }, chart.Series.Select(series => series.Name));
        Assert.Equal(new[] { 1d, 3d }, chart.Series[0].Points.Select(point => point.X));
        Assert.Equal(new[] { 1d, 2d, 3d }, chart.Series[1].Points.Select(point => point.X));
        Assert.Equal(new[] { -2d, 8d, 0d }, chart.Series[1].Points.Select(point => point.Y));
        Assert.Equal(15d, chart.Total);
        Assert.Contains(ChartKind.StackedColumn, chart.SupportedKinds);
        Assert.Contains(ChartKind.StackedBar, chart.SupportedKinds);
        Assert.DoesNotContain(ChartKind.Pie, chart.SupportedKinds);
    }

    [Fact]
    public void ExplicitCoordinatePairsUseTheirNamesRatherThanPropertyOrder()
    {
        var chart = _service.Project([
            new { Label = "Samples", Y = 2d, X = 1.25 },
            new { Label = "Final", X = 48.5, Y = 7d }
        ]);

        Assert.True(chart.UsesScatterCoordinates);
        Assert.Empty(chart.CategoryLabels);
        Assert.Equal(new[] { ChartKind.Scatter, ChartKind.Line }, chart.SupportedKinds);
        Assert.Equal(new[] { (1.25, 2d), (48.5, 7d) }, Assert.Single(chart.Series).Points.Select(point => (point.X, point.Y)));
    }

    [Fact]
    public void NonFiniteNumbersAreNotPlotPointsAndSignedDataIsNotASectorChart()
    {
        var empty = _service.Project([double.NaN, double.PositiveInfinity, float.NegativeInfinity]);
        Assert.False(empty.HasData);
        var chart = _service.Project([double.NaN, -2, double.NegativeInfinity, 7]);
        Assert.Equal(new[] { string.Empty, "2", string.Empty, "4" }, chart.CategoryLabels);
        Assert.Equal(new[] { -2d, 7d }, Assert.Single(chart.Series).Points.Select(point => point.Y));
        Assert.DoesNotContain(ChartKind.Donut, chart.SupportedKinds);
    }
}
