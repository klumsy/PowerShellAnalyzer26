using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using static PowerShellAnalyzer.Application.Services.CapturedOutputComparison;

namespace PowerShellAnalyzer.Tests;

public sealed class OutputComparisonSearchTests
{
    [Fact]
    public void FindsExactVisibleFieldsAndDoesNotIndexMissingValuePlaceholders()
    {
        var same = new ComparedOutputField("Survey.Status", Status.SameCaptured, Text("Ready"), Text("Ready"));
        var changed = new ComparedOutputField("Survey['North Deck']", Status.Changed, Text("on standby"), Text("Active"));
        var absent = new ComparedOutputField("Survey.Notes", Status.Added, null, Text("Active"));
        var redacted = new ComparedOutputField("Survey.Credential", Status.Unavailable, null, null);
        var row = new ComparedOutputRow("Harbor", Status.Changed, "#10", "#12", "Details", [same, changed, absent, redacted]);
        var token = TestContext.Current.CancellationToken;

        var result = OutputComparisonSearch.Find([row], " ACTIVE ", includeSameFields: false, token);
        Assert.Equal([0, 1], result.Select(hit => hit.FieldIndex));
        Assert.Same(changed, result[0].Field);
        Assert.Same(absent, result[1].Field);
        Assert.All(result, hit => Assert.Same(row, hit.Row));
        Assert.Equal(1, Assert.Single(OutputComparisonSearch.Find([row], "north deck", includeSameFields: true, token)).FieldIndex);
        Assert.Empty(OutputComparisonSearch.Find([row], "not captured", includeSameFields: true, token));
        Assert.Empty(OutputComparisonSearch.Find([row], "not present", includeSameFields: true, token));
        Assert.Empty(OutputComparisonSearch.Find([row], "ready", includeSameFields: false, token));
        Assert.Same(redacted, Assert.Single(OutputComparisonSearch.Find([row], "credential", includeSameFields: true, token)).Field);
        var rowOnly = Assert.Single(OutputComparisonSearch.Find([row], "#12", includeSameFields: false, token));
        Assert.Equal((-1, null), (rowOnly.FieldIndex, rowOnly.Field));

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => OutputComparisonSearch.Find([row], "active", true, canceled.Token));
    }

    private static CapturedOutputScalar Text(string value) => new("System.String", value);
}
