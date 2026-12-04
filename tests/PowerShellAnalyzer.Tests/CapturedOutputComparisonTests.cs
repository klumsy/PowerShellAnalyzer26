using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using Diff = PowerShellAnalyzer.Application.Services.CapturedOutputComparison.Status;

namespace PowerShellAnalyzer.Tests;

public sealed class CapturedOutputComparisonTests
{
    [Fact]
    public void TypedKeysPairReorderedRowsWithoutConflatingStringAndInteger()
    {
        var before = Side([Record(1, Int("42"), Int("9")), Record(2, String("42"), Int("11")), Record(3, Int("100"), Int("99"))]);
        var after = Side([Record(1, String("42"), Int("11")), Record(2, Int("42"), String("9")), Record(3, Int("101"), Int("77"))]);
        Assert.Equal(new[] { "Id", "Reading" }, CapturedOutputComparison.MatchKeys(before, after));
        var rows = CapturedOutputComparison.Compare(before, after, "iD", TestContext.Current.CancellationToken);

        var changed = Assert.Single(rows, row => row.Difference == Diff.Changed);
        Assert.Equal(("42  [Int32]", "#1", "#2"), (changed.Identity, changed.BeforeRow, changed.AfterRow));
        Assert.Equal((1, 2), (changed.BeforeNumber, changed.AfterNumber));
        var reading = Assert.Single(changed.Fields, field => field.Name == "Reading");
        Assert.Equal((Diff.Changed, "9", "Int32", "9", "String"),
            (reading.Difference, reading.BeforeText, reading.BeforeType, reading.AfterText, reading.AfterType));
        Assert.Equal(("42  [String]", "#2", "#1"),
            (rows[0].Identity, rows[0].BeforeRow, rows[0].AfterRow));
        Assert.Equal(Diff.SameCaptured, rows[0].Difference);
        Assert.Equal("101  [Int32]", Assert.Single(rows, row => row.IsAdded).Identity);
        Assert.Equal("100  [Int32]", Assert.Single(rows, row => row.IsRemoved).Identity);
    }

    [Fact]
    public void DuplicateUnknownAndPartialKeysDoNotProduceGuessedMatchesOrRemovals()
    {
        var before = Side([Record(1, Int("4"), Int("9")), Record(2, Int("4"), Int("11")), Record(3, Int("100"), Int("99"))]);
        var after = Side([Record(1, Int("4"), Int("32")), Record(2, null, Int("28"))], total: 3, complete: false);
        var rows = CapturedOutputComparison.Compare(before, after, "Id", TestContext.Current.CancellationToken);

        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Equal(Diff.Unavailable, row.Difference));
        Assert.Contains("Duplicate", rows[0].Detail);
        Assert.Equal("2 rows", rows[0].BeforeRow);
        Assert.Null(rows[0].BeforeNumber);
        Assert.Null(rows[0].AfterNumber);
        Assert.Contains("partial", rows[1].Detail);
        Assert.Equal((3, (int?)null), (rows[1].BeforeNumber, rows[1].AfterNumber));
        Assert.Contains("no comparable Id", rows[2].Detail);
        Assert.Equal(((int?)null, 2), (rows[2].BeforeNumber, rows[2].AfterNumber));
    }

    [Fact]
    public void FieldAbsenceAndSameDisplayAreNotClaimsAboutDeferredOrIncompleteShapes()
    {
        var oldKnown = new CapturedOutputField("Stable", Int("41"));
        var old = Record(1, Int("8"), Int("12")) with
        {
            ComparableShape = new(false, [oldKnown, new("Deferred", null), new("None", new("null", "<null>"))])
        };
        var latest = Record(1, Int("8"), Int("12")) with
        {
            ComparableShape = new(true, [oldKnown, new("Deferred", null), new("None", new("null", "<null>")), new("New", Int("1"))])
        };
        var paired = Assert.Single(CapturedOutputComparison.Compare(Side([old]), Side([latest]), null, TestContext.Current.CancellationToken));
        Assert.Equal(Diff.Unavailable, paired.Difference);
        Assert.Equal(Diff.Unavailable, Assert.Single(paired.Fields, row => row.Name == "New").Difference);
        Assert.Equal(Diff.Unavailable, Assert.Single(paired.Fields, row => row.Name == "Deferred").Difference);
        Assert.Equal(Diff.SameCaptured, Assert.Single(paired.Fields, row => row.Name == "None").Difference);
    }

    private static CapturedOutputScalar Int(string value) => new("System.Int32", value);
    private static CapturedOutputScalar String(string value) => new("System.String", value);
    private static CapturedPipelineObject Record(int position, CapturedOutputScalar? key, CapturedOutputScalar value) =>
        new(position, "System.Management.Automation.PSCustomObject", "PSCustomObject", "", [])
        { ComparableShape = new(true, [new("Id", key), new("Reading", value)]) };
    private static CapturedOutputComparison.Side Side(CapturedPipelineObject[] rows, int? total = null, bool complete = true) =>
        new(new(total ?? rows.Length, rows), complete);
}
