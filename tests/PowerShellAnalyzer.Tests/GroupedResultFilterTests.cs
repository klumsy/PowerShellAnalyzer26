using System.Collections.Frozen;
using System.Management.Automation;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedResultFilterTests
{
    [Fact]
    public void AllTermsMatchCapturedCellsAndReplacedRowsGetRechecked()
    {
        var token = TestContext.Current.CancellationToken;
        var north = Row(0, "North", "Warning");
        var south = Row(1, "South", "Warning");
        var table = new ResultTableProjection(["Name", "Status"], [north, south]);
        var match = GroupedResultFilter.Create("north warning", table, token);
        Assert.Same(north, Assert.Single(match.Match(table)));

        var updated = Row(0, "North", "Ready");
        Assert.Empty(match.Match(new ResultTableProjection(table.Columns, [updated, south])));
        Assert.Same(north, Assert.Single(match.Match(table)));
    }

    [Fact]
    public void KeptCriteriaReevaluateRowsSharingAnOrdinalAndPreserveTypedMatching()
    {
        var token = TestContext.Current.CancellationToken;
        var projection = new ResultTableProjectionService();
        var old = projection.Project([AsOutput("North", 1)]);
        var original = GroupedResultFilter.Create("north", old, token,
            [ResultColumnPredicate.Keep("Signal", ResultFacetKey.Read(old.Rows[0], "Signal"))]);
        Assert.True(original.HasPreparedMatches);
        var kept = original.ForNextCapture();
        Assert.False(kept.HasPreparedMatches);
        Assert.Equal(original.Query, kept.Query);
        Assert.Equal(original.Columns, kept.Columns);
        var next = projection.Project([AsOutput("North", "1"), AsOutput("North next", 1), AsOutput("North", 1, false)]);
        Assert.Same(next.Rows[1], Assert.Single(kept.Match(next, token)));
        Assert.Same(next.Rows[1], Assert.Single(kept.Match(next, token)));
    }

    [Fact]
    public void FacetsUseTypedIdentityIncludeMissingAndDoNotReadDeferredProperties()
    {
        var token = TestContext.Current.CancellationToken;
        var numeric = AsOutput("North", 1);
        var text = AsOutput("North", "1");
        var blank = AsOutput("East", null);
        var missing = AsOutput("East", null, hasSignal: false);
        var deferred = AsOutput("South", null, hasSignal: false);
        deferred.Properties.Add(new PSScriptProperty("Signal", ScriptBlock.Create("throw 'must not run'")));
        var table = new ResultTableProjectionService().Project([numeric, text, blank, missing, deferred, AsOutput("South", 1L)]);
        var facet = ResultColumnFacet.Read(table, "Signal", token);
        Assert.True(facet.IsComplete);
        Assert.Equal(5, facet.Values.Count);
        Assert.Equal(new[] { "Blank", "Deferred", "Missing", "number", "text" },
            facet.Values.Select(value => value.Key.Kind).Order(StringComparer.Ordinal));
        var number = Assert.Single(facet.Values, value => value.Key.Kind == "number");
        var stringValue = Assert.Single(facet.Values, value => value.Key.Kind == "text");
        Assert.Equal("1", number.Display);
        Assert.Equal("1", stringValue.Display);
        Assert.Equal(2, number.Count);
        var filter = GroupedResultFilter.Create("north", table, token, [new("Signal", new[] { number.Key }.ToFrozenSet())]);
        Assert.Same(numeric, Assert.Single(filter.Match(table)).Source);
        var changed = new ResultTableProjectionService().Project([AsOutput("North", "1")]);
        Assert.Empty(filter.Match(changed));
    }

    [Fact]
    public void HighCardinalityDoesNotPresentAPartialChoiceSet()
    {
        var token = TestContext.Current.CancellationToken;
        var rows = Enumerable.Range(0, ResultColumnFacet.DistinctLimit + 1)
            .Select(index => Row(index, index.ToString(System.Globalization.CultureInfo.InvariantCulture), "Ready")).ToArray();
        var table = new ResultTableProjection(["Name", "Status"], rows);
        Assert.True(ResultColumnFacet.Read(table, "Status", token).IsComplete);
        var facet = ResultColumnFacet.Read(table, "Name", token);
        Assert.False(facet.IsComplete);
        Assert.Empty(facet.Values);
    }

    [Fact]
    public void CellActionsDoNotNeedAFacetAndExcludingOneValueRefinesTheRange()
    {
        var token = TestContext.Current.CancellationToken;
        var number = AsOutput("Number", 520);
        var text = AsOutput("Text", "520");
        var table = new ResultTableProjectionService().Project([
            number, text, .. Enumerable.Range(1, 540).Select(value => AsOutput("Station", value))]);
        Assert.False(ResultColumnFacet.Read(table, "Signal", token).IsComplete);
        var key = ResultFacetKey.Read(table.Rows[0], "Signal");
        var only = ResultColumnPredicate.Keep("Signal", key);
        var matching = GroupedResultFilter.Create("", table, token, [only]).Match(table).ToArray();
        Assert.Equal(2, matching.Length);
        Assert.DoesNotContain(matching, row => ReferenceEquals(row.Source, text));

        var excluded = ResultColumnPredicate.Exclude("Signal", key, current: null);
        Assert.Contains(GroupedResultFilter.Create("", table, token, [excluded]).Match(table), row => ReferenceEquals(row.Source, text));
        Assert.DoesNotContain(GroupedResultFilter.Create("", table, token, [excluded]).Match(table), row => ReferenceEquals(row.Source, number));
        Assert.Empty(GroupedResultFilter.Create("", table, token, [ResultColumnPredicate.Exclude("Signal", key, only)]).Match(table));

        var range = ResultColumnRange.Parse(ResultRangeKind.Number, "519", "521").Range!;
        var refined = ResultColumnPredicate.Exclude("Signal", key, new("Signal", range));
        Assert.Equal(range, refined.Range);
        Assert.Equal(new[] { "519", "521" }, GroupedResultFilter.Create("", table, token, [refined]).Match(table).Select(row => row["Signal"]));

        var dialog = new ResultColumnFiltersViewModel(table.Columns, [refined]);
        dialog.SetFacet(dialog.SelectedColumn!, ResultColumnFacet.Read(table, "Signal", token));
        Assert.Contains("1 exact value excluded", dialog.Notice);
        dialog.UpperBound = "522";
        var updated = Assert.Single(dialog.Capture());
        Assert.Contains((IEnumerable<ResultFacetKey>)updated.Excluded, value => value == key);
        Assert.Equal("522", updated.Range!.Upper);
        dialog.ResetColumn();
        Assert.Empty(dialog.Capture());
    }

    [Fact]
    public void EditingAnExclusionChecklistRetainsAnOpenEndedExclusion()
    {
        var token = TestContext.Current.CancellationToken;
        var table = new ResultTableProjectionService().Project([AsOutput("North", 1), AsOutput("South", 2), AsOutput("East", 3)]);
        var excluded = ResultColumnPredicate.Exclude("Signal", ResultFacetKey.Read(table.Rows[0], "Signal"), current: null);
        var dialog = new ResultColumnFiltersViewModel(table.Columns, [excluded]);
        var column = dialog.SelectedColumn!;
        dialog.SetFacet(column, ResultColumnFacet.Read(table, "Signal", token));
        Assert.False(Assert.Single(dialog.VisibleValues, value => value.Display == "1").IsChecked);
        Assert.Single(dialog.VisibleValues, value => value.Display == "2").IsChecked = false;
        var rule = Assert.Single(dialog.Capture());
        Assert.Null(rule.Allowed);
        Assert.Equal(2, rule.Excluded.Count);

        var appended = new ResultTableProjectionService().Project([AsOutput("New capture", 4)]);
        Assert.True(rule.Includes(Assert.Single(appended.Rows)));
    }

    [Fact]
    public void NumericRangesUseExactCapturedNumbersEvenWhenDistinctChoicesAreCapped()
    {
        var token = TestContext.Current.CancellationToken;
        const long target = 9_007_199_254_740_993;
        var exact = AsOutput("Exact", target);
        var table = new ResultTableProjectionService().Project([
            .. Enumerable.Range(0, ResultColumnFacet.DistinctLimit + 1).Select(index => AsOutput("Other", index)),
            exact, AsOutput("Rounded", (double)target), AsOutput("Text", "9007199254740993"), AsOutput("NaN", double.NaN),
            AsOutput("Infinity", double.PositiveInfinity), AsOutput("Blank", null), AsOutput("Missing", null, hasSignal: false)]);
        var facet = ResultColumnFacet.Read(table, "Signal", token);
        Assert.False(facet.IsComplete);
        Assert.True(facet.HasNumbers);
        Assert.False(facet.HasDates);

        var (range, error) = ResultColumnRange.Parse(ResultRangeKind.Number, "9.007199254740993e15", "9007199254740993");
        Assert.Empty(error);
        var filter = GroupedResultFilter.Create("", table, token, [new("Signal", Assert.IsType<ResultColumnRange>(range))]);
        Assert.Same(exact, Assert.Single(filter.Match(table)).Source);
        foreach (var invalid in new[] { "NaN", "Infinity", "1,200", "1e2147483647", ".", "1.2.3" })
            Assert.NotEmpty(ResultColumnRange.Parse(ResultRangeKind.Number, invalid, "").Error);
        Assert.NotEmpty(ResultColumnRange.Parse(ResultRangeKind.Number, "2", "1").Error);
        Assert.Null(ResultColumnRange.Parse(ResultRangeKind.Number, " ", "").Range);
    }

    [Fact]
    public void IsoRangeNormalizesOffsetsAndAnEndDateIncludesItsWholeDay()
    {
        var token = TestContext.Current.CancellationToken;
        var date = new DateOnly(2026, 3, 14);
        var early = AsOutput("Day", date);
        var midnight = AsOutput("After", new DateTime(2026, 3, 15));
        var offset = AsOutput("Offset", new DateTimeOffset(2026, 3, 15, 1, 0, 0, TimeSpan.FromHours(2)));
        var table = new ResultTableProjectionService().Project([early, midnight, offset, AsOutput("Text", "2026-03-14T23:00Z")]);
        var (day, error) = ResultColumnRange.Parse(ResultRangeKind.Date, "2026-03-14", "2026-03-14");
        Assert.Empty(error);
        Assert.Equal(new object[] { early, offset },
            GroupedResultFilter.Create("", table, token, [new("Signal", day!)]).Match(table).Select(row => row.Source));
        var (instant, formatError) = ResultColumnRange.Parse(ResultRangeKind.Date, "2026-03-15T01:00:00+02:00", "2026-03-14T23:00:00Z");
        Assert.Empty(formatError);
        Assert.Same(offset, Assert.Single(GroupedResultFilter.Create("", table, token, [new("Signal", instant!)]).Match(table)).Source);
        Assert.NotEmpty(ResultColumnRange.Parse(ResultRangeKind.Date, "03/14/2026", "").Error);
        Assert.NotEmpty(ResultColumnRange.Parse(ResultRangeKind.Date, "2026-03-15", "2026-03-14").Error);
    }

    private static PSObject AsOutput(string name, object? signal, bool hasSignal = true)
    {
        var row = new PSObject();
        row.Properties.Add(new PSNoteProperty("Name", name));
        if (hasSignal) row.Properties.Add(new PSNoteProperty("Signal", signal));
        return row;
    }

    private static ResultTableRow Row(int index, string name, string status) =>
        new(new object(), new Dictionary<string, string> { ["Name"] = name, ["Status"] = status }, index);
}
