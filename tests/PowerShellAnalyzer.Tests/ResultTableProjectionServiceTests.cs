using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultTableProjectionServiceTests
{
    [Fact]
    public void AppendPreservesPreviousRowsAndDiscoversLateColumns()
    {
        var service = new ResultTableProjectionService();
        var first = new CountedProperty();
        var projection = service.Append(service.Project([]), [first]);
        var expanded = service.Append(projection, [new { Status = "ready" }, "scalar"]);

        Assert.Equal(1, first.GetReadCount());
        Assert.Equal(new[] { "Type", "Name" }, projection.Columns);
        Assert.Equal(new[] { "Type", "Name", "Status", "Value" }, expanded.Columns);
        Assert.Same(Assert.Single(projection.Rows), expanded.Rows[0]);
        Assert.Equal(new[] { 0, 1, 2 }, expanded.Rows.Select(row => row.OutputIndex));
    }

    [Fact]
    public void CapturedClassUsesClrIdentityAndDoesNotConsumeReservedLookingProperties()
    {
        var wrapper = PSObject.AsPSObject(new FirstNamespace.Item());
        wrapper.TypeNames.Insert(0, "Custom.Declared.Type");
        var names = new[] { "Type", "(Type)", "(None)", "Output class", "Property: Output class" };
        foreach (var name in names)
        {
            wrapper.Properties.Add(new PSNoteProperty(name, name));
        }

        var projection = new ResultTableProjectionService().Project([wrapper, new SecondNamespace.Item()]);
        var (first, second) = (projection.Rows[0], projection.Rows[1]);
        var classKey = ResultTableColumn.OutputClassKey;
        Assert.Equal(typeof(FirstNamespace.Item), first.OutputClass);
        Assert.Equal(typeof(SecondNamespace.Item), second.OutputClass);
        Assert.Equal("Item", first[classKey]);
        Assert.Equal(first[classKey], second[classKey]);
        Assert.NotEqual(first.GetGroupingKey(classKey), second.GetGroupingKey(classKey));
        var keys = names.Select(ResultTableColumn.PropertyKey).ToArray();
        Assert.Equal(names, keys.Select(key => first[key]));
        Assert.Equal(projection.Columns.Count, projection.Columns.Select(key => ResultTableColumn.Label(key)).Distinct().Count());
        Assert.NotEqual(ResultTableColumn.PropertyKey("Type"), ResultTableColumn.PropertyKey("\0Type"));
    }

    private static class FirstNamespace
    {
        internal sealed class Item;
    }

    private static class SecondNamespace
    {
        internal sealed class Item;
    }

    private sealed class CountedProperty
    {
        private int _readCount;
        public int GetReadCount() => _readCount;
        public string Name
        {
            get
            {
                _readCount++;
                return "first";
            }
        }
    }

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

    [Fact]
    public void DefersRunspaceBoundPropertiesWithoutLosingTheirColumnsOrDirectValues()
    {
        var value = new PSObject();
        value.Properties.Add(new PSNoteProperty("Name", "actual"));
        value.Properties.Add(new PSScriptProperty("Computed", ScriptBlock.Create("throw 'not for Results'")));
        value.Properties.Add(new PSAliasProperty("AliasForComputed", "Computed"));

        var row = Assert.Single(new ResultTableProjectionService().Project([value]).Rows);
        Assert.Equal("actual", row["Name"]);
        Assert.Equal(ResultPropertyReadPolicy.DeferredValue, row["Computed"]);
        Assert.Equal(ResultPropertyReadPolicy.DeferredValue, row["AliasForComputed"]);
    }
}
