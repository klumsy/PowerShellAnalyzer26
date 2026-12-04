using System.Collections;
using System.Collections.Specialized;
using System.Management.Automation;
using System.Security;
using System.Text.Json;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsSnapshotTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CapturesOnlyAfterTheOwnedRunspaceIsIdle()
    {
        await using var session = new PowerShellSession("stored-results-capture");
        using var held = new ManualResetEventSlim();
        session.NativeRunspace.SessionStateProxy.SetVariable("holdCaptureTest", held);
        var events = await session.ExecuteAsync(new ExecutionRequest("$holdCaptureTest.Wait()"), Token);
        try
        {
            Assert.Null(await session.CaptureResultSnapshotAsync(["older output"], 1, Token));
        }
        finally { held.Set(); }
        await foreach (var _ in events.ReadAllAsync(Token)) { }

        var snapshot = Assert.IsType<ResultSnapshot>(await session.CaptureResultSnapshotAsync(["older output"], 1, Token));
        Assert.Equal("older output", Assert.Single(snapshot.Roots).Text);
    }

    [Fact]
    public void PreservesKnownNestedDataWithoutCallingDisplayCodeGettersOrUnknownEnumerators()
    {
        var probe = new LiveProbe();
        var record = new PSObject();
        var dictionary = new OrderedDictionary
        {
            ["name"] = "North Ridge",
            [(object)17] = new object?[] { 42m, null, new List<int> { 3, 5 } },
            [probe] = true
        };
        using var secret = new SecureString();
        secret.AppendChar('x');
        record.Properties.Add(new PSNoteProperty("Map", dictionary));
        record.Properties.Add(new PSNoteProperty("CustomSource", probe));
        record.Properties.Add(new PSNoteProperty("Credential", new PSCredential("private identity", secret)));
        record.Properties.Add(new PSScriptProperty("Derived", ScriptBlock.Create("throw 'Must not execute'")));
        record.Properties.Add(new PSNoteProperty("Self", record));

        var snapshot = ResultSnapshotProjection.Capture([record], 1, Token);
        var root = Assert.Single(snapshot.Roots);
        Assert.Equal(ResultSnapshotKind.Record, root.Kind);
        var map = Assert.Single(root.Children, child => child.Name == "Map");
        Assert.True(root.ChildrenComplete);
        Assert.Equal(new[] { "name", "17", "<key 2: LiveProbe>" }, map.Children.Select(child => child.Name));
        Assert.Equal("North Ridge", map.Children[0].Text);
        Assert.Equal("Int32", map.Children[1].KeyTypeName);
        Assert.Equal("Decimal", map.Children[1].Children[0].TypeName);
        Assert.Equal("42", map.Children[1].Children[0].Text);
        Assert.Equal(ResultSnapshotKind.Null, map.Children[1].Children[1].Kind);
        Assert.Equal(["3", "5"], map.Children[1].Children[2].Children.Select(child => child.Text));
        Assert.Equal(ResultSnapshotKind.Deferred, Assert.Single(root.Children, row => row.Name == "Derived").Kind);
        Assert.Equal(ResultSnapshotKind.Cycle, Assert.Single(root.Children, row => row.Name == "Self").Kind);
        Assert.Equal(ResultSnapshotKind.Opaque, Assert.Single(root.Children, row => row.Name == "CustomSource").Kind);
        var redacted = Assert.Single(root.Children, row => row.Name == "Credential");
        Assert.Equal(("<credential>", ResultSnapshotKind.Redacted), (redacted.Text, redacted.Kind));
        Assert.Empty(redacted.Children);
        Assert.Equal(0, probe.Calls);
        Assert.True(snapshot.HasOmissions);
    }

    [Fact]
    public void LimitsDeepLargeAndExcessOutputWithExplicitOmissions()
    {
        object deep = "unreached";
        for (var i = 0; i <= ResultSnapshot.MaxDepth; i++)
            deep = new[] { deep };
        var large = new string('x', ResultSnapshot.MaxTextLength + 1);
        var snapshot = ResultSnapshotProjection.Capture([deep, large], 900, Token);
        Assert.True(snapshot.HasOmissions);
        Assert.Equal(900, snapshot.OutputCount);
        Assert.Equal(2, snapshot.Roots.Count);
        Assert.Equal(ResultSnapshot.MaxTextLength, snapshot.Roots[1].Text.Length);
        var tail = snapshot.Roots[0];
        for (var i = 0; i < ResultSnapshot.MaxDepth; i++)
            tail = Assert.Single(tail.Children);
        Assert.Equal(ResultSnapshotKind.Truncated, tail.Kind);
        Assert.Null(tail.ChildrenComplete);

        var many = ResultSnapshotProjection.Capture([Enumerable.Repeat(0, 20_000).ToArray()], 1, Token);
        Assert.Equal(ResultSnapshot.MaxNodes - 1, Assert.Single(many.Roots).Children.Count);
        Assert.False(Assert.Single(many.Roots).ChildrenComplete);
        Assert.True(many.HasOmissions);
    }

    [Fact]
    public async Task FileRoundTripPreservesNestedValuesAndCannotOverwriteExistingFiles()
    {
        var folder = Directory.CreateTempSubdirectory("psa-results-store-");
        try
        {
            var path = Path.Combine(folder.FullName, "survey.psa-results.json");
            var store = new JsonResultsSnapshotStore();
            var original = ResultSnapshotProjection.Capture(
                [new OrderedDictionary { ["Station"] = "North Ridge", ["Samples"] = new[] { true, false } }], 1, Token);
            await store.WriteNewAsync(path, original, Token);
            var reopened = await store.ReadAsync(path, Token);
            Assert.Equal(original.CapturedAt, reopened.CapturedAt);
            Assert.False(reopened.HasOmissions);
            Assert.False(reopened.OutputIncomplete);
            Assert.True(Assert.Single(reopened.Roots).ChildrenComplete);
            Assert.True(reopened.Roots[0].Children[1].ChildrenComplete);
            Assert.Equal("North Ridge", Assert.Single(reopened.Roots).Children[0].Text);
            Assert.Equal(["true", "false"], reopened.Roots[0].Children[1].Children.Select(child => child.Text));
            var bytes = await File.ReadAllBytesAsync(path, Token);
            await Assert.ThrowsAsync<IOException>(() => store.WriteNewAsync(path, original, Token));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Token));
            Assert.Single(folder.EnumerateFileSystemInfos());

            var incompletePath = Path.Combine(folder.FullName, "stopped.psa-results.json");
            await store.WriteNewAsync(incompletePath, original with { OutputIncomplete = true }, Token);
            var incomplete = await store.ReadAsync(incompletePath, Token);
            Assert.True(incomplete.OutputIncomplete);
            Assert.False(incomplete.HasOmissions);
            Assert.Equal(original.OutputCount, incomplete.Roots.Count);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task OpensVersionOneWithoutAssumingCoverageForAContainerInAPartialCapture()
    {
        var folder = Directory.CreateTempSubdirectory("psa-results-v1-");
        try
        {
            var path = Path.Combine(folder.FullName, "legacy.psa-results.json");
            await File.WriteAllTextAsync(path, """
                {"format":"PowerShellAnalyzer.Results","version":1,"snapshot":{
                "capturedAt":"2026-11-01T00:00:00Z","outputCount":1,"hasOmissions":true,"roots":[
                {"name":"0","typeName":"OrderedDictionary","text":"[0 captured]","kind":"dictionary","children":[]}]}}
                """, Token);
            var old = await new JsonResultsSnapshotStore().ReadAsync(path, Token);
            Assert.Null(Assert.Single(old.Roots).ChildrenComplete);
            var current = ResultSnapshotProjection.Capture([new OrderedDictionary { ["Ready"] = true }], 1, Token);
            var row = Assert.Single(SavedResultsComparison.Compare(old, current, null, Token));
            Assert.True(row.IsUnavailable);
            Assert.Contains(row.Fields, field => field.Name == "$[\"Ready\"]" &&
                field.Difference == CapturedOutputComparison.Status.Unavailable);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("""{"format":"PowerShellAnalyzer.Results","version":99,"snapshot":null}""", false)]
    [InlineData("""{"format":"PowerShellAnalyzer.Results","version":1,"version":2,"snapshot":null}""", true)]
    [InlineData("""{"format":"PowerShellAnalyzer.Results","version":1,"snapshot":{"capturedAt":"2026-11-01T00:00:00Z","outputCount":1,"roots":[{"name":"0","typeName":"String","text":"abc","kind":"scalar","children":[null]}],"hasOmissions":false}}""", false)]
    [InlineData("""{"format":"PowerShellAnalyzer.Results","version":1,"snapshot":{"capturedAt":"2026-11-01T00:00:00Z","outputCount":1,"roots":[{"name":"0","typeName":"Object[]","text":"[0 captured]","kind":"sequence","children":[],"childrenComplete":true}],"hasOmissions":true}}""", false)]
    [InlineData("""{"format":"PowerShellAnalyzer.Results","version":2,"snapshot":{"capturedAt":"2026-11-01T00:00:00Z","outputCount":1,"roots":[{"name":"0","typeName":"String","text":"abc","kind":"scalar","children":[],"childrenComplete":true}],"hasOmissions":false}}""", false)]
    [InlineData("""{"format":"PowerShellAnalyzer.Results","version":2,"snapshot":{"capturedAt":"2026-11-01T00:00:00Z","outputCount":1,"roots":[{"name":"0","typeName":"Object[]","text":"[0 captured]","kind":"sequence","children":[],"childrenComplete":false}],"hasOmissions":false}}""", false)]
    public async Task RejectsUnsupportedOrMalformedSnapshots(string text, bool malformedJson)
    {
        var folder = Directory.CreateTempSubdirectory("psa-results-invalid-");
        try
        {
            var path = Path.Combine(folder.FullName, "broken.json");
            await File.WriteAllTextAsync(path, text, Token);
            var store = new JsonResultsSnapshotStore();
            if (malformedJson)
                await Assert.ThrowsAsync<JsonException>(() => store.ReadAsync(path, Token));
            else
                await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(path, Token));
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class LiveProbe : IEnumerable
    {
        public int Calls { get; private set; }

        public IEnumerator GetEnumerator()
        {
            Calls++;
            throw new InvalidOperationException();
        }

        public override string ToString()
        {
            Calls++;
            return "unavailable";
        }
    }
}
