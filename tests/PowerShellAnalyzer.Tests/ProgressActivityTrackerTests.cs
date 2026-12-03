using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ProgressActivityTrackerTests
{
    [Fact]
    public void GroupsLateParentsAndKeepsSiblingOrderStableWhileTheHeaderUsesTheLatestRecord()
    {
        var tracker = new ProgressActivityTracker();
        var root = Update(4, "Build");
        var child = Update(5, "Download", parent: 4);
        var sibling = Update(6, "Publish");
        Assert.True(tracker.Apply(child));
        Assert.Equal(0, Assert.Single(tracker.Capture().Rows).Depth);
        tracker.Apply(root);
        tracker.Apply(sibling);
        var before = tracker.Capture();
        Assert.Equal([(4, 0), (5, 1), (6, 0)], BeforeOrAfter(before));
        Assert.Equal("Build", before.Rows[1].ParentActivity);
        var changed = child with { PercentComplete = 40 };
        Assert.True(tracker.Apply(changed));
        Assert.False(tracker.Apply(changed));
        Assert.Same(changed, tracker.Current);
        Assert.Equal(BeforeOrAfter(before), BeforeOrAfter(tracker.Capture()));
        Assert.Same(child, before.Rows[1].Update);

        tracker.Apply(root with { IsCompleted = true });
        Assert.Equal([(5, 0), (6, 0)], BeforeOrAfter(tracker.Capture()));
        tracker.Apply(child with { IsCompleted = true });
        Assert.Same(sibling, tracker.Current);

        static (int, int)[] BeforeOrAfter(ProgressActivitySnapshot snapshot) =>
            snapshot.Rows.Select(row => (row.Update.ActivityId, row.Depth)).ToArray();
    }

    [Fact]
    public void CyclicLinksNeverHideAnActivityOrRecurse()
    {
        var tracker = new ProgressActivityTracker();
        tracker.Apply(Update(1, "First", parent: 2));
        tracker.Apply(Update(2, "Second", parent: 1));
        tracker.Apply(Update(3, "Dependent", parent: 2));
        tracker.Apply(Update(4, "Self", parent: 4));
        Assert.Equal([1, 2, 3, 4], tracker.Capture().Rows.Select(row => row.Update.ActivityId));
        Assert.All(tracker.Capture().Rows, row => Assert.Equal(0, row.Depth));
    }

    [Fact]
    public void BoundsTheTrackedAndShownActivitiesWithoutLosingAnUpdateToAnOlderId()
    {
        var tracker = new ProgressActivityTracker();
        tracker.Apply(Update(0, "Ongoing"));
        for (int id = 1; id < ProgressActivityTracker.MaximumTracked; id++) tracker.Apply(Update(id, "Other"));
        tracker.Apply(Update(0, "Recent"));
        tracker.Apply(Update(ProgressActivityTracker.MaximumTracked, "Newest"));
        var snapshot = tracker.Capture();
        Assert.Equal(ProgressActivityTracker.MaximumTracked, snapshot.TrackedCount);
        Assert.Equal(ProgressActivityTracker.MaximumShown, snapshot.Rows.Count);
        Assert.True(snapshot.HasEvictedActivities);
        Assert.Equal("Recent", snapshot.Rows[0].Update.Activity);
        Assert.DoesNotContain(snapshot.Rows, row => row.Update.ActivityId == 1);
        Assert.False(tracker.Apply(Update(1, "Evicted") with { IsCompleted = true }));
        tracker.Clear();
        Assert.Null(tracker.Current);
        Assert.False(tracker.Capture().HasEvictedActivities);
        Assert.Empty(tracker.Capture().Rows);
    }

    private static ProgressUpdate Update(int id, string title, int parent = -1) =>
        new(id, title, "Working", -1, -1) { ParentActivityId = parent };
}
