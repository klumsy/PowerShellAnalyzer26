using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class NestedInspectorEditIntegrationTests
{
    internal const string Source = """
        $global:psaNestedGetterHits = 0
        $psaNested = [pscustomobject]@{ Timeout = 7; Label = 'relay' }
        $psaNested | Add-Member ScriptProperty Deferred {
            $global:psaNestedGetterHits++; 123
        }
        $psaRoot = [pscustomobject]@{
            Direct = $psaNested
            Items = [object[]]@($psaNested)
            Map = [ordered]@{ 'east/relay' = $psaNested }
        }
        $psaRoot
        """;

    [Theory]
    [InlineData("$.Direct.Timeout")]
    [InlineData("$.Items[0].Timeout")]
    [InlineData("$.Map['east/relay'].Timeout")]
    public async Task WritesOneTypedStoredNoteThroughAnExactPathWithoutReadingGetters(string path)
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("nested-edit");
        await using var peer = new PowerShellSession("nested-edit-peer");
        var root = Assert.IsType<PSObject>(Assert.Single(await RunAsync(session, Source, token)));
        var snapshot = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(root, false, null, 0, token));
        Assert.True(Node(snapshot, path).CanEditNestedNote);
        Assert.False(Node(snapshot, "$.Direct.Deferred").CanEditNestedNote);
        Assert.Null(await peer.OpenInspectorNestedNoteEditAsync(root, snapshot, path, token));
        Assert.Null(await session.OpenInspectorNestedNoteEditAsync(root, snapshot with { }, path, token));
        var draft = Assert.IsType<InspectorNestedNoteDraft>(await session.OpenInspectorNestedNoteEditAsync(root, snapshot, path, token));
        Assert.Equal(("Int32", "7"), (draft.TypeName, draft.Text));
        var invalid = await session.ApplyInspectorNestedNoteEditAsync(draft, "7 + 1", token);
        Assert.Null(invalid.Snapshot);
        Assert.Contains("literal", invalid.Error);
        var result = await session.ApplyInspectorNestedNoteEditAsync(draft, "12", token);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(12, Assert.IsType<int>(result.Confirmed?.RawValue));
        Assert.Equal("12", Node(result.Snapshot, "$.Direct.Timeout").DisplayValue);
        Assert.Equal("12", Node(result.Snapshot, "$.Items[0].Timeout").DisplayValue);
        Assert.Equal("12", Node(result.Snapshot, "$.Map['east/relay'].Timeout").DisplayValue);
        Assert.Null((await session.ApplyInspectorNestedNoteEditAsync(draft, "15", token)).Snapshot);
        Assert.Null(await session.OpenInspectorNestedNoteEditAsync(root, snapshot, path, token));
        var values = await RunAsync(session, "$psaRoot.Direct.Timeout; $psaNested.Timeout; $global:psaNestedGetterHits", token);
        Assert.Equal([12, 12, 0], values.Select(value => Assert.IsType<int>(value)));
    }

    [Fact]
    public async Task RejectsReplacedArrayItemAndAnOlderExecutionEvenWhenTheNoteTextMatches()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("stale-nested-edit");
        var root = Assert.IsType<PSObject>(Assert.Single(await RunAsync(session, Source, token)));
        var original = Assert.IsType<PSObject>(root.Properties["Direct"].Value);
        var arrayRaw = root.Properties["Items"].Value;
        var array = Assert.IsAssignableFrom<Array>(arrayRaw is PSObject wrapper ? wrapper.BaseObject : arrayRaw);
        var path = "$.Items[0].Timeout";
        var snapshot = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(root, false, null, 0, token));
        var first = Assert.IsType<InspectorNestedNoteDraft>(await session.OpenInspectorNestedNoteEditAsync(root, snapshot, path, token));
        var replacement = new PSObject();
        replacement.Properties.Add(new PSNoteProperty("Timeout", 7));
        array.SetValue(replacement, 0);
        var detached = await session.ApplyInspectorNestedNoteEditAsync(first, "12", token);
        Assert.Null(detached.Snapshot);
        Assert.Contains("changed", detached.Error);
        Assert.Equal(7, original.Properties["Timeout"].Value);
        Assert.Equal(7, replacement.Properties["Timeout"].Value);

        var recaptured = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(root, false, null, 0, token));
        var second = Assert.IsType<InspectorNestedNoteDraft>(await session.OpenInspectorNestedNoteEditAsync(root, recaptured, path, token));
        await RunAsync(session, "$null = 1", token);
        Assert.Null((await session.ApplyInspectorNestedNoteEditAsync(second, "13", token)).Snapshot);
        Assert.Equal(7, replacement.Properties["Timeout"].Value);
    }

    [Fact]
    public async Task DiscardedAndPreviewOnlyDraftsHaveNoAuthority()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("read-only-nested");
        var root = Assert.IsType<PSObject>(Assert.Single(await RunAsync(session, Source, token)));
        const string path = "$.Direct.Timeout";
        var preview = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(root, true, null, 0, token));
        Assert.False(Node(preview, path).CanEditNestedNote);
        Assert.Null(await session.OpenInspectorNestedNoteEditAsync(root, preview, path, token));
        var snapshot = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(root, false, null, 0, token));
        var draft = Assert.IsType<InspectorNestedNoteDraft>(await session.OpenInspectorNestedNoteEditAsync(root, snapshot, path, token));
        session.DiscardInspectorNestedNoteEdit(draft);
        Assert.Null((await session.ApplyInspectorNestedNoteEditAsync(draft, "14", token)).Snapshot);
        Assert.Equal(7, Assert.Single(await RunAsync(session, "$psaRoot.Direct.Timeout", token)));
    }

    private static ObjectInspectionNode Node(ObjectInspectionSnapshot snapshot, string path) =>
        Flatten(snapshot.Tree).Single(node => node.CapturedPath == path);

    private static IEnumerable<ObjectInspectionNode> Flatten(IEnumerable<ObjectInspectionNode> roots) =>
        roots.SelectMany(node => new[] { node }.Concat(Flatten(node.Children)));

    private static async Task<IReadOnlyList<object?>> RunAsync(PowerShellSession session, string source, CancellationToken token)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest(source), token);
        await foreach (var item in reader.ReadAllAsync(token))
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
                return completed.Summary.OutputObjects;
            }
        throw new InvalidOperationException("No execution summary.");
    }
}
