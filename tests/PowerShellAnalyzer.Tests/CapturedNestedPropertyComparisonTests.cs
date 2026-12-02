using System.Collections;
using System.Collections.Specialized;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using static PowerShellAnalyzer.Application.Models.CapturedPropertyComparison.Difference;

namespace PowerShellAnalyzer.Tests;

public sealed class CapturedNestedPropertyComparisonTests
{
    [Fact]
    public void SameSizeArraysAndReorderedMapsCanContainRealChanges()
    {
        var array = new[] { 8, 12, 24 };
        var map = new OrderedDictionary { ["O'Brien"] = 14, ["Retired"] = 1, ["Exact"] = 50 };
        var before = Capture(Bag(("Slots", array), ("Metrics", map), ("Details", Bag(("Mode", "stable")))));
        array[1] = 77;
        map["O'Brien"] = 999;
        var after = Capture(Bag(("Slots", new[] { 8, 18, 24 }),
            ("Metrics", new OrderedDictionary { ["Exact"] = 50, ["O'Brien"] = 22, ["New"] = 2 }),
            ("Details", Bag(("mode", "stable")))));

        var rows = Compare(before, after);
        Assert.Equal(("12", "18", Changed), Values("$.Slots[1]"));
        Assert.Equal(("14", "22", Changed), Values("$.Metrics['O''Brien']"));
        Assert.Equal(("50", "50", SameDisplay), Values("$.Metrics['Exact']"));
        Assert.Equal(Added, Row("$.Metrics['New']").Kind);
        Assert.Equal(Removed, Row("$.Metrics['Retired']").Kind);
        Assert.Equal(SameDisplay, Row("$.Details.mode").Kind);
        Assert.DoesNotContain(rows, row => row.Name is "Slots" or "Metrics");

        CapturedPropertyComparison.Row Row(string path) => Assert.Single(rows, row => row.Name == path);
        (string, string, CapturedPropertyComparison.Difference) Values(string path) =>
            (Row(path).BaselineValue, Row(path).CurrentValue, Row(path).Kind);
    }

    [Fact]
    public void PartialBranchesDoNotReadMoreOrClaimMissingItemsWereAdded()
    {
        var before = Capture(Bag(("Slots", new[] { 8, 12, 24 }), ("Other", 5), ("Omitted", new[] { 3 })), maximumChildren: 2);
        var after = Capture(Bag(("Slots", new[] { 8, 18, 24 }), ("Other", 5), ("Omitted", new[] { 4 })), maximumChildren: 8);
        var rows = Compare(before, after);
        Assert.Contains(rows, row => row is { Name: "Slots", Kind: Unavailable, CoverageNotice: not null });
        Assert.Contains(rows, row => row is { Name: "Omitted", Kind: Unavailable, CoverageNotice: not null });
        Assert.Contains(rows, row => row is { Name: "$.Slots[1]", Kind: Changed });
        Assert.Contains(rows, row => row is { Name: "$.Slots[2]", Kind: Unavailable, BaselineValue: "(not captured)" });
        Assert.DoesNotContain(rows, row => row.Kind is Added or Removed);
    }

    [Fact]
    public void OnlyStableStringKeysInMapsAndCapturedReadableLeavesAreCompared()
    {
        using var secure = new System.Security.SecureString();
        var details = Bag(("Secret", secure), ("Pending", new object()));
        details.Properties.Add(new PSScriptProperty("Probe", ScriptBlock.Create("throw 'This getter must not run'")));
        var left = Capture(Bag(("Details", details), ("Metrics", new Hashtable { [1] = "old", ["Exact"] = 4 })));
        var right = Capture(Bag(("Details", details), ("Metrics", new Hashtable { [2] = "new", ["Exact"] = 6 })));
        var rows = Compare(left, right);
        Assert.Contains(rows, row => row is { Name: "Metrics", Kind: Unavailable, CoverageNotice: not null });
        Assert.DoesNotContain(rows, row => row.Name.Contains("[key#", StringComparison.Ordinal));
        Assert.Contains(rows, row => row is { Name: "$.Metrics['Exact']", Kind: Changed });
        Assert.Contains(rows, row => row is { Name: "$.Details.Secret", Kind: Unavailable, BaselineValue: "<secure value>" });
        Assert.Contains(rows, row => row is { Name: "$.Details.Pending", Kind: Unavailable });
        Assert.Contains(rows, row => row is { Name: "$.Details.Probe", Kind: Unavailable });
        Assert.DoesNotContain(rows, row => row.BaselineValue.Contains("must not run", StringComparison.Ordinal));
    }

    [Fact]
    public void CanCompareAdditionalPagesOnlyAfterTheInspectorHasCapturedThem()
    {
        var service = new ObjectInspectionService();
        var token = TestContext.Current.CancellationToken;
        var left = service.Inspect(Bag(("Slots", new[] { 3, 4, 5 })), maxChildren: 2, evaluateDeferred: false);
        var right = Capture(Bag(("Slots", new[] { 3, 4, 7 })));
        var before = CapturedPropertyComparison.Capture("Before paging", left, token);
        Assert.Contains(Compare(before, right), row => row is { Name: "$.Slots[2]", Kind: Unavailable });
        var root = Assert.Single(left.Tree);
        var slot = Assert.Single(root.Children);
        var continuation = Assert.IsAssignableFrom<IObjectInspectionCollectionContinuation>(slot.CollectionContinuation);
        var completed = slot.AppendCapturedCollectionPage(continuation.ReadNext());
        var paged = CapturedPropertyComparison.Capture("After paging", left with { Tree = [root with { Children = [completed] }] }, token);
        Assert.Contains(Compare(paged, right), row => row is { Name: "$.Slots[2]", Kind: Changed, BaselineValue: "5", CurrentValue: "7" });
        Assert.DoesNotContain(Compare(paged, right), row => row is { Name: "Slots", Kind: Unavailable });
    }

    private static CapturedPropertyComparison.Snapshot Capture(PSObject value, int maximumChildren = 12) =>
        CapturedPropertyComparison.Capture("Fixture",
            new ObjectInspectionService().Inspect(value, maxDepth: 5, maxChildren: maximumChildren, evaluateDeferred: false),
            TestContext.Current.CancellationToken);

    private static IReadOnlyList<CapturedPropertyComparison.Row> Compare(CapturedPropertyComparison.Snapshot before,
        CapturedPropertyComparison.Snapshot after) =>
        CapturedPropertyComparison.Compare(before, after, TestContext.Current.CancellationToken);

    private static PSObject Bag(params (string Name, object? Value)[] values)
    {
        var bag = new PSObject();
        foreach (var (name, value) in values) bag.Properties.Add(new PSNoteProperty(name, value));
        return bag;
    }
}
