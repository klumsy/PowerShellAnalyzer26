using System.Collections.Specialized;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using static PowerShellAnalyzer.Application.Services.CapturedOutputComparison;
using static PowerShellAnalyzer.Application.Models.ResultSnapshotKind;

namespace PowerShellAnalyzer.Tests;

public sealed class SavedResultsComparisonTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void RestoresAReorderedRowByKeyAndReportsExactNestedPaths()
    {
        var before = Capture(
            Record("Shelter", Map("Survey", Entry("Samples", Sequence("Samples", Number("0", "18"), Number("1", "24"))))),
            Record("Ridge", Number("Capacity", "3")), Record("Retired"));
        var after = Capture(
            Record("Ridge", Number("capacity", "3")),
            Record("Shelter", Map("Survey", Entry("Samples", Sequence("Samples", Number("0", "18"), Number("1", "27"))),
                Entry("Ready", new("Ready", "Boolean", "true", Scalar, [])))),
            Record("New"));

        var rows = SavedResultsComparison.Compare(before, after, "Station", Token);
        var shelter = Assert.Single(rows, row => row.Identity == "Shelter  [String]");
        Assert.Equal(("#1", "#2", Status.Changed), (shelter.BeforeRow, shelter.AfterRow, shelter.Difference));
        Assert.Contains(shelter.Fields, field => field.Name == "$.Survey[\"Samples\"][1]" &&
            field.Difference == Status.Changed && field.BeforeText == "24" && field.AfterText == "27");
        Assert.Contains(shelter.Fields, field => field.Name == "$.Survey[\"Ready\"]" &&
            field.Difference == Status.Added && field.BeforeText == "(not present)");
        Assert.Contains(rows, row => row.Identity == "Ridge  [String]" && row.Difference == Status.SameCaptured);
        Assert.Contains(rows, row => row.Identity == "Retired  [String]" && row.IsRemoved);
        Assert.Contains(rows, row => row.Identity == "New  [String]" && row.IsAdded);
        Assert.All(SavedResultsComparison.Compare(before, after, null, Token), row => Assert.True(row.IsChanged));
    }

    [Fact]
    public void MatchesTypeAndExactSpellingForDictionaryKeysAndTypeForRowKeys()
    {
        var oldMap = Map("Map", Entry("4", Text("4", "old"), "Int32"), Entry("4", Text("4", "keep")),
            Entry("A", Number("A", "9")), Entry("a", Number("a", "10")));
        var newMap = Map("Map", Entry("a", Number("a", "10")), Entry("A", Number("A", "9")),
            Entry("4", Text("4", "keep")), Entry("4", Text("4", "changed"), "Int32"));
        var before = Capture(Row(Number("Station", "4"), oldMap), Record("4"));
        var after = Capture(Record("4"), Row(Number("Station", "4"), newMap));

        var rows = SavedResultsComparison.Compare(before, after, "station", Token);
        Assert.Equal(["4  [String]", "4  [Int32]"], rows.Select(row => row.Identity));
        var changed = Assert.Single(rows, row => row.IsChanged);
        Assert.Equal(("#1", "#2"), (changed.BeforeRow, changed.AfterRow));
        var detail = Assert.Single(changed.Fields, field => field.Difference != Status.SameCaptured);
        Assert.Equal("$.Map[\"4\": \"Int32\"]", detail.Name);
        Assert.Equal(("old", "changed"), (detail.BeforeText, detail.AfterText));
        Assert.Equal([1, 0], detail.BeforeIndexes.ToArray());
        Assert.Equal([1, 3], detail.AfterIndexes.ToArray());
    }

    [Fact]
    public void PartialSnapshotsDoNotClaimEqualityForClippedTextOrAbsenceForMissingRowsAndFields()
    {
        var before = Capture(Record("Ridge", Text("Name", "clip\u2026"), Number("Reading", "18"),
            new("Credential", "PSCredential", "<credential>", Redacted, []))) with { HasOmissions = true, OutputCount = 2 };
        var after = Capture(Record("Ridge", Text("Name", "clip\u2026"), Number("Reading", "24"), Number("Limit", "10"),
            new("Credential", "PSCredential", "<credential>", Redacted, [])), Record("Orchard")) with { HasOmissions = true };
        var rows = SavedResultsComparison.Compare(before, after, "Station", Token);
        var ridge = Assert.Single(rows, row => row.IsChanged);
        Assert.Contains(ridge.Fields, field => field.Name == "$.Reading" && field.Difference == Status.Changed);
        Assert.Contains(ridge.Fields, field => field.Name == "$.Name" && field.Difference == Status.Unavailable);
        Assert.Contains(ridge.Fields, field => field.Name == "$.Limit" && field.Difference == Status.Unavailable);
        Assert.Contains(ridge.Fields, field => field.Name == "$.Credential" && field is { Before: null, After: null });
        var orchard = Assert.Single(rows, row => row.Identity == "Orchard  [String]");
        Assert.Equal(Status.Unavailable, orchard.Difference);
        Assert.Null(orchard.BeforeNumber);
        Assert.Equal(2, orchard.AfterNumber);

        var reordered = SavedResultsComparison.Compare(after, before, "Station", Token);
        Assert.DoesNotContain(reordered, row => row.IsRemoved);
        Assert.DoesNotContain(reordered.SelectMany(row => row.Fields), field => field.Difference == Status.Removed);
    }

    [Fact]
    public void AnOmissionDoesNotHideChangesInCompleteCapturedCollections()
    {
        var old = CaptureReading(new() { ["Retired"] = 18 }, [1]);
        var current = CaptureReading(new() { ["Ready"] = 24 }, [1, 2]);
        Assert.True(old.HasOmissions);
        Assert.True(current.HasOmissions);

        var row = Assert.Single(SavedResultsComparison.Compare(old, current, null, Token));
        Assert.True(row.IsChanged);
        Assert.Contains(row.Fields, field => field.Name == "$[\"Readings\"][\"Ready\"]" && field.Difference == Status.Added);
        Assert.Contains(row.Fields, field => field.Name == "$[\"Readings\"][\"Retired\"]" && field.Difference == Status.Removed);
        Assert.Contains(row.Fields, field => field.Name == "$[\"Samples\"][1]" && field.Difference == Status.Added);
        Assert.Contains(row.Fields, field => field.Name == "$[\"Deferred\"]" && field.Difference == Status.Unavailable);
        Assert.Contains("coverage is partial", row.Detail);

        static ResultSnapshot CaptureReading(OrderedDictionary readings, int[] samples) =>
            ResultSnapshotProjection.Capture([new OrderedDictionary
            {
                ["Readings"] = readings,
                ["Samples"] = samples,
                ["Deferred"] = new object()
            }], 1, Token);
    }

    [Fact]
    public void ExhaustingTheBudgetDoesNotProveAbsenceOrEqualityInAnIncompleteCollection()
    {
        var before = CaptureReadings([.. Enumerable.Repeat(1, ResultSnapshot.MaxNodes)]);
        var after = CaptureReadings([1]);
        var root = Assert.Single(before.Roots);
        Assert.False(root.ChildrenComplete);
        Assert.False(root.Children.Single(branch => branch.Name == "Samples").ChildrenComplete);
        Assert.True(Assert.Single(after.Roots).ChildrenComplete);

        var row = Assert.Single(SavedResultsComparison.Compare(before, after, null, Token));
        Assert.Contains(row.Fields, field => field.Name == "$[\"Notes\"]" && field.Difference == Status.Unavailable);
        Assert.Contains(row.Fields, field => field.Name == "$[\"Samples\"][1]" && field.Difference == Status.Removed);
        Assert.DoesNotContain(row.Fields, field => field.Difference == Status.Added);
        Assert.True(Assert.Single(SavedResultsComparison.Compare(before, before, null, Token)).IsUnavailable);

        static ResultSnapshot CaptureReadings(int[] samples) =>
            ResultSnapshotProjection.Capture([new OrderedDictionary { ["Samples"] = samples, ["Notes"] = "On site" }], 1, Token);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Station")]
    public void IncompletePipelinesHaveUnprovenMissingRowsButCanCompareCapturedValues(string? key)
    {
        var before = Capture(Record("Ridge", Number("Reading", "18")), Record("Harbor"));
        var after = Capture(Record("Ridge", Number("Reading", "24"))) with { OutputIncomplete = true };
        Assert.False(after.HasOmissions);
        Assert.Equal(after.OutputCount, after.Roots.Count);

        var rows = SavedResultsComparison.Compare(before, after, key, Token);
        Assert.Contains(Assert.Single(rows, row => row.IsChanged).Fields, field => field.Name == "$.Reading" &&
            field.BeforeText == "18" && field.AfterText == "24");
        Assert.Single(rows, row => row.IsUnavailable);
        Assert.DoesNotContain(rows, row => row.IsRemoved);

        var reverse = SavedResultsComparison.Compare(after, before, key, Token);
        Assert.Single(reverse, row => row.IsUnavailable);
        Assert.DoesNotContain(reverse, row => row.IsAdded);
    }

    [Fact]
    public void DuplicateKeysAndUnknownDictionaryEntriesAreNotPaired()
    {
        var before = Capture(Record("duplicate"), Record("duplicate"), Record("Ridge",
            Map("Survey", Entry("<key 0: Object>", Text("unknown", "old"), "Object")))) with { HasOmissions = true };
        var after = Capture(Record("duplicate"), Record("Ridge", Map("Survey", Entry("known", Text("known", "new")))));
        var rows = SavedResultsComparison.Compare(before, after, "Station", Token);
        var duplicate = Assert.Single(rows, row => row.Identity == "duplicate  [String]");
        Assert.Equal(Status.Unavailable, duplicate.Difference);
        Assert.Contains("Duplicate", duplicate.Detail);
        var ridge = Assert.Single(rows, row => row.Identity == "Ridge  [String]");
        Assert.Equal(Status.Unavailable, ridge.Difference);
        Assert.Contains(ridge.Fields, field => field.Name.Contains("unmatched child", StringComparison.Ordinal));
        Assert.DoesNotContain(ridge.Fields, field => field.Difference == Status.Added);
    }

    [Fact]
    public void LongPathsAreBoundedAndComparisonIsCancelable()
    {
        var longName = new string('s', 600);
        var before = Capture(Record("Ridge", Text(longName, "a")));
        var after = Capture(Record("Ridge", Text(longName, "b")));
        var row = Assert.Single(SavedResultsComparison.Compare(before, after, null, Token));
        var item = Assert.Single(row.Fields, field => field.Difference == Status.Unavailable);
        Assert.Equal("$ [path limit]", item.Name);
        Assert.True(item.BeforeIndexes.IsDefault && item.AfterIndexes.IsDefault);
        Assert.True(row.IsUnavailable);
        Assert.Throws<OperationCanceledException>(() => SavedResultsComparison.Compare(before, after, "Station", new(true)));
    }

    [Fact]
    public void ComparesEveryRowAtTheSnapshotNodeLimit()
    {
        var rowCount = 100;
        var fieldsPerRow = ResultSnapshot.MaxNodes / rowCount - 2; // Include the record and its identity field.
        var baseline = Capture(Enumerable.Range(1, rowCount).Select(number => Reading(number, changeLast: false)).ToArray());
        var current = Capture(Enumerable.Range(1, rowCount).Reverse().Select(number => Reading(number, changeLast: true)).ToArray());
        var rows = SavedResultsComparison.Compare(baseline, current, "Station", Token);
        Assert.Equal(rowCount, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.True(row.IsChanged);
            Assert.Equal(fieldsPerRow + 1, row.Fields.Count);
            Assert.Single(row.Fields, entry => entry.Difference == Status.Changed);
        });

        ResultSnapshotNode Reading(int number, bool changeLast) => Record($"Station {number}",
            Enumerable.Range(1, fieldsPerRow)
                .Select(index => Number($"Reading{index}", changeLast && index == fieldsPerRow ? "9" : "7")).ToArray());
    }

    private static ResultSnapshot Capture(params ResultSnapshotNode[] roots) => new(DateTimeOffset.UtcNow, roots.Length, roots, false);
    private static ResultSnapshotNode Record(string key, params ResultSnapshotNode[] children) =>
        Row([Text("Station", key), .. children]);
    private static ResultSnapshotNode Row(params ResultSnapshotNode[] children) =>
        new("0", "PSCustomObject", "[captured]", ResultSnapshotKind.Record, children);
    private static ResultSnapshotNode Map(string name, params ResultSnapshotNode[] children) =>
        new(name, "OrderedDictionary", "[captured]", Dictionary, children);
    private static ResultSnapshotNode Sequence(string name, params ResultSnapshotNode[] children) =>
        new(name, "Object[]", "[captured]", ResultSnapshotKind.Sequence, children);
    private static ResultSnapshotNode Entry(string key, ResultSnapshotNode value, string type = "String") =>
        value with { Name = key, KeyTypeName = type };
    private static ResultSnapshotNode Number(string name, string value) => new(name, "Int32", value, Scalar, []);
    private static ResultSnapshotNode Text(string name, string value) => new(name, "String", value, Scalar, []);
}
