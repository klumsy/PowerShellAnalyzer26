using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ChartProjectionServiceTests
{
    private readonly ChartProjectionService _service = new();

    [Fact]
    public void ProjectsScalarNumbersIntoBars()
    {
        var projection = _service.Project([1, 2, 3]);

        Assert.True(projection.HasData);
        Assert.Collection(
            projection.Bars,
            item => Assert.Equal(("1", 1d), (item.Label, item.Value)),
            item => Assert.Equal(("2", 2d), (item.Label, item.Value)),
            item => Assert.Equal(("3", 3d), (item.Label, item.Value)));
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

        Assert.Collection(
            projection.Bars,
            item => Assert.Equal(("alpha", 3d), (item.Label, item.Value)),
            item => Assert.Equal(("beta", 7.5d), (item.Label, item.Value)));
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

        var bar = Assert.Single(projection.Bars);
        Assert.Equal("Total", bar.Label);
        Assert.Equal(42d, bar.Value);
        Assert.Equal(100d, bar.SharePercent);
    }

    [Fact]
    public void SkipsNonNumericValues()
    {
        var projection = _service.Project(["alpha", new { Name = "beta", State = "Ready" }]);

        Assert.False(projection.HasData);
        Assert.Empty(projection.Bars);
    }
}
