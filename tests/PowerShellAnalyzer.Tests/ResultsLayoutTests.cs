using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsLayoutTests
{
    private static readonly ResultsLayout Saved = new(
        [new("Station", true, 205), new("Type", false, null), new("\0Type", true, null), new("Delay", true, 126)],
        ["(Type)", "Delay"], [new("Delay", true), new("Station")]);

    [Fact]
    public async Task VersionTwoRestoresGroupOrderAndSkipsAMissingMeasure()
    {
        var folder = Directory.CreateTempSubdirectory("psa-rank-layout-test-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var store = new JsonResultsLayoutStore();
            var path = Path.Combine(folder.FullName, "ranked.psa-layout.json");
            var order = new ResultGroupOrder(ResultGroupOrderKind.Average, true, "Delay");
            await store.WriteNewAsync(path, Saved with { GroupOrder = order }, token);
            Assert.Contains("\"version\": 2", await File.ReadAllTextAsync(path, token));
            var actual = await store.ReadAsync(path, token);
            Assert.Equal(order, actual.GroupOrder);
            Assert.Equal(order, new ResultsLayoutReview(actual, Saved, "ranked", "runspace1").After.GroupOrder);

            var noMetric = new ResultsLayout([new("Station", true, null), new("Type", true, null)], ["Station"], [new("Station")]);
            var review = new ResultsLayoutReview(actual, noMetric, "ranked", "runspace2");
            Assert.True(review.CanApply);
            Assert.Null(review.After.GroupOrder);
            Assert.Contains("will be skipped", review.Notice);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteNewAsync(Path.Combine(folder.FullName, "invalid.json"),
                Saved with { GroupOrder = order with { Column = "Unknown" } }, token));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task RoundTripsLayoutIncludingReservedPropertiesAndNeverOverwrites()
    {
        var folder = Directory.CreateTempSubdirectory("psa-layout-test-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var store = new JsonResultsLayoutStore();
            var path = Path.Combine(folder.FullName, "survey.psa-layout.json");
            await store.WriteNewAsync(path, Saved, token);
            var actual = await store.ReadAsync(path, token);
            Assert.Equal(Saved.Columns, actual.Columns);
            Assert.Equal(Saved.GroupBy, actual.GroupBy);
            Assert.Equal(Saved.SortBy, actual.SortBy);
            var original = await File.ReadAllBytesAsync(path, token);
            await Assert.ThrowsAsync<IOException>(() => store.WriteNewAsync(path, Saved with { GroupBy = [] }, token));
            Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
            Assert.Single(folder.GetFiles());
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                store.WriteNewAsync(Path.Combine(folder.FullName, "cancelled.json"), Saved, cancellation.Token));
            Assert.Single(folder.GetFiles());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("\"version\":1", "\"version\":2")]
    [InlineData("\"version\":1", "\"version\":1,\"version\":1")]
    [InlineData("\"version\":1", "\"version\":1,\"rows\":[1,2]")]
    [InlineData("\"shown\":true", "\"shown\":false")]
    [InlineData("\"width\":205", "\"width\":4097")]
    [InlineData("\"width\":205", "\"width\":-5")]
    [InlineData("\"column\":\"Station\"", "\"column\":\"Missing\"")]
    [InlineData("\"groupBy\":[]", "\"groupBy\":[\"Station\",\"Station\"]")]
    [InlineData("\"groupBy\":[]", "\"groupBy\":null")]
    [InlineData("\"key\":\"Station\"", "\"key\":\"\\u001BStation\"")]
    public async Task RejectsUnknownFieldsInvalidBoundsAndRules(string from, string to)
    {
        var folder = Directory.CreateTempSubdirectory("psa-layout-invalid-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            const string valid = """
                {"format":"PowerShellAnalyzer.ResultsLayout","version":1,"layout":{
                  "columns":[{"key":"Station","shown":true,"width":205}],
                  "groupBy":[],"sortBy":[{"column":"Station","descending":false}]
                }}
                """;
            var path = Path.Combine(folder.FullName, "review.psa-layout.json");
            var store = new JsonResultsLayoutStore();
            await File.WriteAllTextAsync(path, valid, token);
            Assert.Single((await store.ReadAsync(path, token)).Columns);
            await File.WriteAllTextAsync(path, valid.Replace(from, to, StringComparison.Ordinal), token);
            var error = await Record.ExceptionAsync(() => store.ReadAsync(path, token));
            Assert.True(error is InvalidDataException or System.Text.Json.JsonException, error?.ToString());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void ReviewMatchesExactPropertyKeysAndKeepsExtraColumnsAndOnlyApplicableRules()
    {
        var current = new ResultsLayout([new("Type", true, null), new("Station", true, null), new("Owner", true, 190)],
            ["Owner"], [new("Owner", true)]);
        var review = new ResultsLayoutReview(Saved, current, "survey.psa-layout.json", "runspace2");
        Assert.True(review.CanApply);
        Assert.Equal(["Station", "Type", "Owner"], review.After.Columns.Select(column => column.Key));
        Assert.False(review.After.Columns[1].Shown);
        Assert.Equal(190, review.After.Columns[2].Width);
        Assert.Equal(["(Type)"], review.After.GroupBy);
        Assert.Equal([new ResultSortCriterion("Station")], review.After.SortBy);
        Assert.Equal(["Apply", "Apply", "Keep", "Unavailable", "Unavailable"], review.Columns.Select(column => column.State));
        Assert.Contains("2 unavailable grouping or sort rules", review.Notice, StringComparison.Ordinal);

        var incompatible = new ResultsLayoutReview(Saved, current with
        {
            Columns = [new("Type", true, null), new("station", true, null)]
        }, "survey.psa-layout.json", "runspace2");
        Assert.False(incompatible.CanApply);
        Assert.Contains("No saved result properties", incompatible.Notice, StringComparison.Ordinal);
        var column = new ResultsLayoutColumn("Type", true, null);
        var onlyType = new ResultsLayoutReview(Saved, current with { Columns = [column, new("Station", false, null)] },
            "survey.psa-layout.json", "runspace2");
        Assert.True(onlyType.CanApply);
        Assert.True(onlyType.After.Columns[0].Shown);
    }

    [Fact]
    public void CannotApplyIfAllMatchesAreHiddenAndTheOnlyShownSavedColumnIsUnavailable()
    {
        var incoming = new ResultsLayout([new("Station", false, null), new("Region", true, null)], ["Region"], [new("Region")]);
        var current = new ResultsLayout([new("Station", true, null), new("Type", false, null)], ["Station"], [new("Station")]);
        var review = new ResultsLayoutReview(incoming, current, "missing.json", "runspace1");
        Assert.False(review.CanApply);
        Assert.Equal("This layout would hide every column.", review.Notice);
        Assert.Equal(current.GroupBy, review.After.GroupBy);
        Assert.Equal(current.SortBy, review.After.SortBy);
    }
}
