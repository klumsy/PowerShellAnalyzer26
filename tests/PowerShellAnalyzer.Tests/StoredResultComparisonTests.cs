using System.Collections;
using System.Collections.Specialized;
using System.Management.Automation;
using System.Security;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;
using static PowerShellAnalyzer.Application.Models.CapturedPropertyComparison.Difference;

namespace PowerShellAnalyzer.Tests;

public sealed class StoredResultComparisonTests
{
    [Fact]
    public void MatchesTypedStoredValuesAndExactNestedKeysWithoutTouchingUnreadValues()
    {
        var token = TestContext.Current.CancellationToken;
        using var secret = new SecureString();
        secret.AppendChar('x');
        var tripwire = new ThrowOnRead();
        var baseline = Record(("Typed", 42), ("Null", null), ("OnlyBefore", true), ("Secret", secret), ("Opaque", tripwire),
            ("State", new OrderedDictionary { ["bearing, west"] = "Ready", ["Label"] = "same", ["Plan"] = new[] { 1, 2 } }));
        var current = Record(("Typed", "42"), ("Null", "<null>"), ("OnlyAfter", true), ("Secret", secret), ("Opaque", tripwire),
            ("State", new OrderedDictionary { ["bearing, west"] = "Service", ["label"] = "same", ["Plan"] = new[] { 1, 7, 9 } }));
        var pair = CapturedPropertyComparison.CompareStoredOutputs("#1", baseline, "#3", current, token);
        Assert.Equal(Changed, Row("Typed").Kind);
        Assert.Equal(("42  [Int32]", "42  [String]"), (Row("Typed").BaselineCell, Row("Typed").CurrentCell));
        Assert.Equal(Changed, Row("Null").Kind);
        Assert.Equal(Removed, Row("OnlyBefore").Kind);
        Assert.Equal(Added, Row("OnlyAfter").Kind);
        Assert.Equal(Unavailable, Row("Secret").Kind);
        Assert.Equal(Unavailable, Row("Opaque").Kind);
        Assert.Equal(0, tripwire.Calls);
        Assert.Equal(("Ready", "Service"), (Row("$.State['bearing, west']").BaselineValue, Row("$.State['bearing, west']").CurrentValue));
        Assert.Equal(Removed, Row("$.State['Label']").Kind);
        Assert.Equal(Added, Row("$.State['label']").Kind);
        Assert.Equal(Changed, Row("$.State['Plan'][1]").Kind);
        Assert.Equal(Added, Row("$.State['Plan'][2]").Kind);
        baseline.Properties["Typed"].Value = 99;
        Assert.Equal("42", Row("Typed").BaselineValue);

        CapturedPropertyComparison.Row Row(string name) => Assert.Single(pair.Rows, row => row.Name == name);
    }

    [Fact]
    public void LimitsAndUnsupportedKeysDoNotEstablishAbsenceOrEquality()
    {
        var token = TestContext.Current.CancellationToken;
        var text = new string('c', 1200);
        var key = new ThrowOnRead();
        var cycle = Record(("Name", "cycle"));
        cycle.Properties.Add(new PSNoteProperty("Self", cycle));
        var baseline = Record(("OpaqueKey", new OrderedDictionary { [key] = 1 }), ("Text", text + "x"),
            ("Array", Enumerable.Range(0, 50).ToArray()), ("Cycle", cycle));
        for (var i = 0; i < 50; i++) baseline.Properties.Add(new PSNoteProperty($"Count{i}", i));
        var current = Record(("OpaqueKey", new OrderedDictionary { ["new"] = 2 }), ("Text", text + "y"),
            ("Array", new[] { 1, 2 }), ("Cycle", cycle), ("Another property", true));
        var pair = CapturedPropertyComparison.CompareStoredOutputs("before", baseline, "after", current, token);
        Assert.False(pair.Baseline.HasCompleteProperties);
        Assert.True(pair.Current.HasCompleteProperties);
        Assert.Equal(Unavailable, Row("Another property").Kind);
        Assert.Equal(Unavailable, Row("Text").Kind);
        Assert.Equal(Unavailable, Row("$.Cycle.Self").Kind);
        Assert.Equal(Unavailable, Row("$.OpaqueKey['new']").Kind);
        Assert.NotNull(Row("OpaqueKey").CoverageNotice);
        Assert.NotNull(Row("Array").CoverageNotice);
        Assert.Equal(Removed, Row("$.Array[47]").Kind);
        Assert.DoesNotContain(pair.Rows, row => row.Name == "$.Array[48]");
        Assert.Equal(0, key.Calls);

        CapturedPropertyComparison.Row Row(string name) => Assert.Single(pair.Rows, row => row.Name == name);
    }

    [Fact]
    public void WholeOutputAndALiteralPropertyOfTheSameNameAreDifferentPaths()
    {
        var pair = CapturedPropertyComparison.CompareStoredOutputs("scalar", 19, "record", Record(("(output value)", 19)),
            TestContext.Current.CancellationToken);
        Assert.Equal(new[] { Removed, Added }, pair.Rows.Select(row => row.Kind));
    }

    [Fact]
    public async Task BusySessionDoesNotCompareLiveOutputsThenCanCompareWhenIdle()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("comparison admission");
        var left = Record(("Count", 1));
        var right = Record(("Count", 2));
        var events = await session.ExecuteAsync(new ExecutionRequest("Start-Sleep -Milliseconds 500"), token);
        Assert.Null(await session.CompareStoredOutputsAsync("left", left, "right", right, token));
        await foreach (var _ in events.ReadAllAsync(token)) { }
        var pair = Assert.IsType<CapturedPropertyComparison.Pair>(await session.CompareStoredOutputsAsync("left", left, "right", right, token));
        Assert.Equal(Changed, Assert.Single(pair.Rows).Kind);
    }

    private static PSObject Record(params (string Name, object? Value)[] values)
    {
        var bag = new PSObject();
        foreach (var (name, value) in values) bag.Properties.Add(new PSNoteProperty(name, value));
        return bag;
    }

    private sealed class ThrowOnRead : IEnumerable
    {
        public int Calls { get; private set; }
        public string Property => Fail<string>();
        public override string ToString() => Fail<string>();
        public IEnumerator GetEnumerator() => Fail<IEnumerator>();
        private T Fail<T>()
        {
            Calls++;
            throw new InvalidOperationException("Comparison consulted an opaque object.");
        }
    }
}
