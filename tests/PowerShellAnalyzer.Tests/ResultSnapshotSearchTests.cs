using System.Collections.Specialized;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultSnapshotSearchTests
{
    [Fact]
    public void FindsNestedValuesAndDisambiguatesTypedDictionaryKeys()
    {
        var map = new OrderedDictionary
        {
            [(object)1] = "numeric",
            ["1"] = "textual",
            ["O'Brien\nRelay"] = new[] { "ordinary", "far beacon" }
        };
        var record = new PSObject();
        record.Properties.Add(new PSNoteProperty("Link Map", map));
        record.Properties.Add(new PSScriptProperty("Computed", ScriptBlock.Create("throw 'must not evaluate'")));
        var snapshot = ResultSnapshotProjection.Capture([record], 1, Token);
        var hit = Assert.Single(ResultSnapshotSearch.Find(snapshot, "FAR beacon", ResultSnapshotSearchField.Value, Token));
        Assert.Equal([0, 0, 2, 1], hit.Indexes);
        const string path = "Output[0].'Link Map'['O''Brien\\nRelay'][1]";
        Assert.Equal(path, ResultSnapshotSearch.GetPath(snapshot, hit.Indexes));
        Assert.Same(hit.Node, Assert.Single(ResultSnapshotSearch.Find(snapshot, path, ResultSnapshotSearchField.Path, Token)).Node);

        var key = Assert.Single(ResultSnapshotSearch.Find(snapshot, "Int32", ResultSnapshotSearchField.Type, Token));
        Assert.Equal("numeric", key.Node.Text);
        Assert.Equal("Output[0].'Link Map'[key#0]", ResultSnapshotSearch.GetPath(snapshot, key.Indexes));
        var text = Assert.Single(ResultSnapshotSearch.Find(snapshot, "textual", ResultSnapshotSearchField.Value, Token));
        Assert.Equal("Output[0].'Link Map'['1']", ResultSnapshotSearch.GetPath(snapshot, text.Indexes));
        Assert.Empty(ResultSnapshotSearch.Find(snapshot, "not evaluated", ResultSnapshotSearchField.Value, Token));
        Assert.Equal(ResultSnapshotKind.Deferred, Assert.Single(ResultSnapshotSearch.Find(snapshot, "Computed", ResultSnapshotSearchField.Path, Token)).Node.Kind);
    }

    [Fact]
    public void RetainsCaptureOrderAndStopsAtTheCaptureBounds()
    {
        var snapshot = ResultSnapshotProjection.Capture([Enumerable.Repeat("test", 9_000).ToArray()], 1, Token);
        var hits = ResultSnapshotSearch.Find(snapshot, "test", ResultSnapshotSearchField.All, Token);
        Assert.Equal(ResultSnapshot.MaxNodes - 1, hits.Count);
        Assert.Equal([0, 0], hits[0].Indexes);
        Assert.Equal([0, 5998], hits[^1].Indexes);
        Assert.True(snapshot.HasOmissions);
        Assert.Null(ResultSnapshotSearch.GetPath(snapshot, [0, 5999]));
        Assert.ThrowsAny<OperationCanceledException>(() => ResultSnapshotSearch.Find(snapshot, "test", ResultSnapshotSearchField.All, new(true)));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
}
