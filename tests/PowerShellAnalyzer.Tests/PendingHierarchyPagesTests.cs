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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepairsASequenceNoteInALatePageWithoutChangingAnAliasOrANewerCapture(bool list)
    {
        var original = MakeSequence("old", "stay");
        var replacement = MakeSequence(null, "new");
        var newer = MakeSequence("external", "keep");
        var owner = SequenceOwner();
        var peer = SequenceOwner();
        var pages = new PendingHierarchyPages();
        var pendingOwner = pages.BeginRead();
        var pendingPeer = pages.BeginRead();
        var pendingNewer = pages.BeginRead();
        var oldNote = CaptureLeaf(owner);
        var aliasedNote = CaptureLeaf(peer);
        owner.Properties["Samples"].Value = replacement;
        pages.RecordCollectionEdit(new ResultHierarchySequenceEdit(owner, "Samples", original, replacement, replacement));
        owner.Properties["Samples"].Value = newer;
        var newerNote = CaptureLeaf(owner);

        pages.CompleteRead(pendingOwner, owner, [oldNote]);
        pages.CompleteRead(pendingPeer, peer, [aliasedNote]);
        pages.CompleteRead(pendingNewer, owner, [newerNote]);

        Assert.Same(replacement, oldNote.RawValue);
        Assert.Same(original, aliasedNote.RawValue);
        Assert.Same(newer, newerNote.RawValue);
        var loaded = oldNote.TakeLoader()!(TestContext.Current.CancellationToken);
        Assert.Equal(("null", "<null>", (object?)null), (loaded[0].TypeName, loaded[0].Contents, loaded[0].RawValue));
        Assert.Equal("new", loaded[1].RawValue);

        IReadOnlyList<string?> MakeSequence(params string?[] items) => list ? new List<string?>(items) : items;

        PSObject SequenceOwner()
        {
            var value = new PSObject();
            value.Properties.Add(new PSNoteProperty("Samples", original));
            return value;
        }
    }

    [Fact]
    public void RebindPublishesReplacementWhenTheOldArrayLoaderHasAlreadyBeenTaken()
    {
        string?[] array = ["old", null];
        string?[] replacement = [null, "new"];
        var owner = new PSObject();
        owner.Properties.Add(new PSNoteProperty("Samples", array));
        var node = CaptureLeaf(owner);
        var oldLoad = node.TakeLoader()!;
        var captured = oldLoad(TestContext.Current.CancellationToken);
        Assert.True(Assert.Single(node.Children).IsPlaceholder);

        new ResultHierarchySequenceEdit(owner, "Samples", array, replacement, replacement).Apply(node);

        Assert.Same(replacement, node.RawValue);
        Assert.Null(node.TakeLoader());
        Assert.Equal("old", captured[0].RawValue);
        Assert.Equal(("null", "<null>"), (node.Children[0].TypeName, node.Children[0].Contents));
        Assert.True(node.Children[0].StartsBranch);
        Assert.Equal("new", node.Children[1].RawValue);
    }

    private static HierarchicalResultNodeViewModel CaptureLeaf(PSObject owner) =>
        Assert.Single(ResultHierarchyProjection.Project(0, owner).TakeLoader()!(TestContext.Current.CancellationToken));
}
