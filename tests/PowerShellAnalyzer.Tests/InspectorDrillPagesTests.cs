using System.Management.Automation;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorDrillPagesTests
{
    private const string Path = "$.Groups[2][2]";

    [Fact]
    public void RestoreReplaysOnlyThePreviouslyVisitedBranchesOnTheExactRoute()
    {
        var (target, plan, member) = MakeVisitedTrail();
        var fresh = Capture(target);
        var restored = plan.Restore(fresh, TestContext.Current.CancellationToken);
        var root = Assert.Single(restored.Tree);
        var sibling = root.Children.Single(node => node.Name == "Archive");
        var groups = root.Children.Single(node => node.Name == "Groups");
        Assert.Equal(4, groups.Children.Count);
        var branch = groups.Children[2];
        Assert.Equal(4, branch.Children.Count);
        Assert.Equal(Path, branch.Children[2].CapturedPath);
        Assert.Same(member, branch.Children[2].CollectionDrillValue?.Value);
        Assert.Same(Assert.Single(fresh.Tree).Children.Single(node => node.Name == "Archive"), sibling);
        Assert.Equal(2, sibling.Children.Count);
        Assert.All(new[] { groups, branch, sibling }, node => Assert.NotNull(node.CollectionContinuation));
    }

    [Fact]
    public void RestoreDoesNotPageThroughAReplacedCollection()
    {
        var (target, plan, _) = MakeVisitedTrail();
        target.Properties["Groups"].Value = new[] { "one", "two", "three" };
        var fresh = Capture(target);
        Assert.Same(fresh, plan.Restore(fresh, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RestoreHonorsCancellationAndNeverPagesPreviewCaptures()
    {
        var (target, plan, _) = MakeVisitedTrail();
        var preview = new ObjectInspectionService().Inspect(target, previewOnly: true, maxChildren: 2);
        Assert.Same(preview, plan.Restore(preview, TestContext.Current.CancellationToken));
        Assert.ThrowsAny<OperationCanceledException>(() => plan.Restore(Capture(target), new CancellationToken(canceled: true)));
    }

    private static (PSObject Target, InspectorDrillPages Plan, PSObject Member) MakeVisitedTrail()
    {
        var member = new PSObject();
        member.Properties.Add(new PSNoteProperty("Station", "North pier"));
        object[] inner = ["0", "1", member, "3", "4"];
        object[] outer = ["0", "1", inner, "3", "4"];
        var target = new PSObject();
        target.Properties.Add(new PSNoteProperty("Groups", outer));
        target.Properties.Add(new PSNoteProperty("Archive", new[] { "0", "1", "2", "3", "4" }));
        var initial = Capture(target);
        var root = Assert.Single(initial.Tree);
        var groups = root.Children.Single(node => node.Name == "Groups");
        groups = groups.AppendCapturedCollectionPage(groups.CollectionContinuation!.ReadNext());
        var children = groups.Children.ToArray();
        children[2] = children[2].AppendCapturedCollectionPage(children[2].CollectionContinuation!.ReadNext());
        var visited = initial with
        {
            Tree = [root with { Children = root.Children.Select(node => node.Name == "Groups" ? groups with { Children = children } : node).ToArray() }]
        };
        return (target, Assert.IsType<InspectorDrillPages>(InspectorDrillPages.Capture(visited, Path)), member);
    }

    private static ObjectInspectionSnapshot Capture(PSObject target) =>
        new ObjectInspectionService().Inspect(target, maxDepth: 6, maxChildren: 2);
}
