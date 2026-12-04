using System.Collections.Specialized;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorPropertiesCaptureTests
{
    [Fact]
    public void KeepsTopLevelSheetValuesAndAlreadyCapturedChildrenWithoutLoadingMore()
    {
        var readings = new OrderedDictionary
        {
            ["Harbor's reading"] = 42,
            ["Never paged"] = 99
        };
        var value = new PSObject();
        value.Properties.Add(new PSNoteProperty("Readings", readings));
        value.Properties.Add(new PSNoteProperty("Field notes", "preserve spaces  \r\n"));
        value.Properties.Add(new PSScriptProperty("Live", ScriptBlock.Create("throw 'getter ran'")));
        var token = TestContext.Current.CancellationToken;
        var inspection = new ObjectInspectionService().Inspect(value, maxChildren: 1, evaluateDeferred: false, cancellationToken: token);
        var capture = Assert.IsType<InspectorPropertiesCapture>(InspectorPropertiesCapture.FromInspection(inspection, token));

        readings["Harbor's reading"] = 55;
        value.Properties["Field notes"].Value = "changed";
        Assert.True(capture.Snapshot.HasOmissions);
        var root = Assert.Single(capture.Snapshot.Roots);
        var dictionary = Assert.Single(root.Children, node => node.Name == "Readings");
        var reading = Assert.Single(dictionary.Children);
        const string path = "$.Readings['Harbor''s reading']";
        Assert.Equal(path, capture.Paths[reading]);
        Assert.Equal("42", reading.Text);
        var notes = Assert.Single(root.Children, node => node.Name == "Field notes");
        Assert.Equal("preserve spaces  \r\n", notes.Text);
        var deferred = Assert.Single(root.Children, node => node.Name == "Live");
        Assert.Equal(ResultSnapshotKind.Deferred, deferred.Kind);
        var hit = Assert.Single(ResultSnapshotSearch.Find(capture.Snapshot, path, ResultSnapshotSearchField.Path,
            token, node => capture.Paths.GetValueOrDefault(node)));
        Assert.Same(reading, hit.Node);
        Assert.Empty(ResultSnapshotSearch.Find(capture.Snapshot, "Never paged", ResultSnapshotSearchField.All, token));
    }

    [Fact]
    public void NeverPublishesTruncatedOrAmbiguousPaths()
    {
        const string duplicate = "$.Shared";
        var item = new ObjectInspectionNode("Shared", "String", "one", [], duplicate);
        var overLimit = item with { Name = "Long", CapturedPath = "$." + new string('x', ResultSnapshot.MaxTextLength), DisplayValue =
            new string('t', ResultSnapshot.MaxTextLength + 30) };
        var root = new ObjectInspectionNode("Object", "Record", "", [item, item with { DisplayValue = "two" }, overLimit], "$");
        var capture = Assert.IsType<InspectorPropertiesCapture>(InspectorPropertiesCapture.FromInspection(
            new("", [], [root], "Record", "", false), TestContext.Current.CancellationToken));
        Assert.True(capture.Snapshot.HasOmissions);
        Assert.Equal("$", Assert.Single(capture.Paths).Value);
        Assert.Equal(ResultSnapshot.MaxTextLength, capture.Snapshot.Roots[0].Children[2].Text.Length);
    }
}
