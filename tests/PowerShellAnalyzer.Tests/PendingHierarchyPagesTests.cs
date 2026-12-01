using System.Management.Automation;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class PendingHierarchyPagesTests
{
    [Fact]
    public void OverlappingReadsReplayOnlyMatchingEditsInOrder()
    {
        var owner = new PSObject();
        owner.Properties.Add(new PSNoteProperty("Count", 5));
        var service = new ObjectInspectionService();
        var pages = new PendingHierarchyPages();
        var olderStart = pages.BeginRead();
        var oldLeaf = CaptureLeaf(owner);
        var before = service.Inspect(owner, evaluateDeferred: false);
        owner.Properties["Count"].Value = 9;
        var middle = service.Inspect(owner, evaluateDeferred: false);
        pages.RecordEdit(owner, before, Assert.Single(middle.SummaryEntries), middle.PassiveObjectIdentity);

        var newerStart = pages.BeginRead();
        var middleLeaf = CaptureLeaf(owner);
        owner.Properties["Count"].Value = 11;
        var after = service.Inspect(owner, evaluateDeferred: false);
        pages.RecordEdit(owner, middle, Assert.Single(after.SummaryEntries), after.PassiveObjectIdentity);

        pages.CompleteRead(newerStart, owner, [middleLeaf]);
        Assert.Equal((11, "11"), (Assert.IsType<int>(middleLeaf.RawValue), middleLeaf.Contents));
        pages.CompleteRead(olderStart, owner, [oldLeaf]);
        Assert.Equal((11, "11"), (Assert.IsType<int>(oldLeaf.RawValue), oldLeaf.Contents));

        var independentStart = pages.BeginRead();
        owner.Properties["Count"].Value = 5;
        var independent = CaptureLeaf(owner);
        pages.CompleteRead(independentStart, owner, [independent]);
        Assert.Equal("5", independent.Contents);
    }

    [Fact]
    public void LeavesAnotherOwnersNotesAndNewerCapturesIntactButRepairsTheNestedCaption()
    {
        var owner = new PSObject();
        owner.Properties.Add(new PSNoteProperty("Count", 5));
        var another = new PSObject();
        another.Properties.Add(new PSNoteProperty("Count", 5));
        var service = new ObjectInspectionService();
        var pages = new PendingHierarchyPages();
        var nestedCaptionStart = pages.BeginRead();
        var newerValueStart = pages.BeginRead();
        var staleCaption = ResultHierarchyProjection.Project(0, owner);
        var otherCaption = ResultHierarchyProjection.Project(1, another);
        var otherLeaf = CaptureLeaf(another);
        var before = service.Inspect(owner, evaluateDeferred: false);
        owner.Properties["Count"].Value = 9;
        var confirmed = service.Inspect(owner, evaluateDeferred: false);
        pages.RecordEdit(owner, before, Assert.Single(confirmed.SummaryEntries), confirmed.PassiveObjectIdentity);

        owner.Properties["Count"].Value = 12;
        var freshCaption = ResultHierarchyProjection.Project(2, owner);
        var freshLeaf = CaptureLeaf(owner);
        pages.CompleteRead(nestedCaptionStart, another, [otherLeaf, staleCaption, otherCaption, freshCaption]);
        pages.CompleteRead(newerValueStart, owner, [freshLeaf]);

        Assert.Equal("Count=9", staleCaption.Contents);
        Assert.Equal("Count=5", otherCaption.Contents);
        Assert.Equal("5", otherLeaf.Contents);
        Assert.Equal("Count=12", freshCaption.Contents);
        Assert.Equal("12", freshLeaf.Contents);
    }

    private static HierarchicalResultNodeViewModel CaptureLeaf(PSObject owner) =>
        Assert.Single(ResultHierarchyProjection.Project(0, owner).TakeLoader()!(TestContext.Current.CancellationToken));
}
