using System.Management.Automation;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorCollectionEditProjectionTests
{
    [Fact]
    public void PatchesOnlyTheExactCapturedPropertyAndLeavesTheInputProjectionAndObjectUnchanged()
    {
        const string name = "Samples.'draft'";
        const string path = "$.'Samples.''draft'''";
        var original = new string?[] { "first", null, "third" };
        var replacement = new string?[] { null, "third", "first" };
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty(name, original));
        target.Properties.Add(new PSNoteProperty("Samples", original));
        target.Properties.Add(new PSScriptProperty("Deferred", ScriptBlock.Create("throw 'unexpected evaluation'")));
        var snapshot = new ObjectInspectionService().Inspect(target, evaluateDeferred: false,
            cancellationToken: TestContext.Current.CancellationToken);
        var entry = Assert.Single(snapshot.SummaryEntries, entry => entry.Name == name);
        var root = Assert.Single(snapshot.Tree);
        var branch = Assert.Single(root.Children, node => node.CapturedPath == path);
        Assert.True(branch.HasCapturedCollectionItems);
        Assert.True(snapshot.HasDeferredReads);

        var updated = ObjectInspectionService.ReplaceCapturedArray(snapshot, entry, replacement);

        Assert.NotSame(snapshot, updated);
        Assert.Same(original, entry.RawValue);
        Assert.Same(original, target.Properties[name].Value);
        Assert.Same(replacement, Assert.Single(updated.SummaryEntries, row => row.Name == name).RawValue);
        var newBranch = Assert.Single(Assert.Single(updated.Tree).Children, node => node.CapturedPath == path);
        Assert.True(newBranch.HasCapturedCollectionItems);
        Assert.Null(newBranch.CollectionContinuation);
        Assert.Equal(new[] { "[0]", "[1]", "[2]" }, newBranch.Children.Select(node => node.Name));
        Assert.Equal(new[] { $"{path}[0]", $"{path}[1]", $"{path}[2]" }, newBranch.Children.Select(node => node.CapturedPath));
        Assert.Equal(new[] { "<null>", "third", "first" }, newBranch.Children.Select(node => node.DisplayValue));
        Assert.Equal(new[] { "first", "<null>", "third" }, branch.Children.Select(node => node.DisplayValue));
        Assert.True(updated.HasDeferredReads);
        foreach (var untouched in new[] { "Samples", "Deferred" })
        {
            Assert.Same(Assert.Single(snapshot.SummaryEntries, row => row.Name == untouched),
                Assert.Single(updated.SummaryEntries, row => row.Name == untouched));
            Assert.Same(Assert.Single(root.Children, node => node.Name == untouched),
                Assert.Single(Assert.Single(updated.Tree).Children, node => node.Name == untouched));
        }
    }
}
