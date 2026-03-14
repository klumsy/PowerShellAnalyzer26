using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultTableProjectionServiceTests
{
    [Fact]
    public void ProjectsScalarValuesIntoValueColumn()
    {
        var service = new ResultTableProjectionService();

        var projection = service.Project(["alpha", 42]);

        Assert.Contains("Type", projection.Columns);
        Assert.Contains("Value", projection.Columns);
        Assert.Equal("alpha", projection.Rows[0]["Value"]);
        Assert.Equal("42", projection.Rows[1]["Value"]);
    }

    [Fact]
    public void ProjectsPsCustomObjectPropertiesIntoColumns()
    {
        var service = new ResultTableProjectionService();
        var value = new
        {
            Name = "alpha",
            Count = 3
        };

        var projection = service.Project([value]);

        Assert.Contains("Name", projection.Columns);
        Assert.Contains("Count", projection.Columns);
        Assert.Equal("alpha", projection.Rows[0]["Name"]);
        Assert.Equal("3", projection.Rows[0]["Count"]);
    }

    [Fact]
    public void ProjectsDictionaryKeysIntoColumns()
    {
        var service = new ResultTableProjectionService();
        var value = new Dictionary<string, object?>
        {
            ["Path"] = "/tmp/demo.ps1",
            ["Enabled"] = true
        };

        var projection = service.Project([value]);

        Assert.Contains("Path", projection.Columns);
        Assert.Contains("Enabled", projection.Columns);
        Assert.Equal("/tmp/demo.ps1", projection.Rows[0]["Path"]);
        Assert.Equal("True", projection.Rows[0]["Enabled"]);
    }
}
