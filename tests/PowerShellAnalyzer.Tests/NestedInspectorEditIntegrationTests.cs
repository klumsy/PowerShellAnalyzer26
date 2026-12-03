using System.Management.Automation;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class NestedInspectorEditIntegrationTests
{
    internal const string PausedPath = "$.Items[0].Timeout";
    private const string Marker = "$marker = 'paused station'";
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

    [Fact]
    public async Task PausedInspectorEditsOnlyTheCurrentLocalRootAndRefreshesItsAliasesAndWatch()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        using var file = new PausedScript();
        await using var session = new PowerShellSession("paused-nested-inspector");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(file.Path, file.StopLine, cancellationToken: token));
        var events = await session.ExecuteAsync(new($"& '{file.Path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File,
            SourcePath: file.Path), token);
        var stop = (await ReadAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
        var local = Assert.Single(stop.Locals, row => row.Name == "psaRoot");
        var root = Assert.IsType<PSObject>(local.RawValue);
        var caller = Assert.Single(stop.CallStack, frame => frame.FunctionName == "Invoke-StationCaller");
        var callerLocal = Assert.Single(caller.Locals, row => row.Name == "psaRoot");
        Assert.True(caller.HasVerifiedLocalScope);
        var preview = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectDebuggerLocalAsync(stop, caller.Index, callerLocal, token));
        Assert.True(preview.IsPreview);
        Assert.False(Node(preview, "$.Direct.Timeout").CanEditNestedNote);

        var unproved = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectObjectAsync(root, false, stop, 0, token));
        Assert.False(Node(unproved, PausedPath).CanEditNestedNote);
        var copiedLocal = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectDebuggerLocalAsync(stop, 0, local with { }, token));
        Assert.False(Node(copiedLocal, PausedPath).CanEditNestedNote);

        var captured = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectDebuggerLocalAsync(stop, 0, local, token));
        Assert.True(Node(captured, PausedPath).CanEditNestedNote);
        Assert.False(Node(captured, "$.Direct.Deferred").CanEditNestedNote);
        var draft = await Open(captured, PausedPath);
        Assert.True(draft.IsPausedLocal);
        Assert.Equal(("Int32", "7"), (draft.TypeName, draft.Text));
        Assert.Contains("literal", (await session.ApplyInspectorNestedNoteEditAsync(draft, "7 + 1", token)).Error);

        var updated = await session.ApplyInspectorNestedNoteEditAsync(draft, "26", token);
        var refreshed = Assert.IsType<DebugStopInfo>(updated.RefreshedStop);
        Assert.Equal((stop.StopId, stop.Line, stop.Column), (refreshed.StopId, refreshed.Line, refreshed.Column));
        var properties = Assert.IsType<ObjectInspectionSnapshot>(updated.Snapshot);
        Assert.Equal("26", Node(properties, "$.Direct.Timeout").DisplayValue);
        Assert.Equal("26", Node(properties, PausedPath).DisplayValue);
        Assert.Equal("26", Node(properties, "$.Map['east/relay'].Timeout").DisplayValue);
        Assert.Null(await session.OpenInspectorNestedNoteEditAsync(root, captured, PausedPath, token));
        var watch = await Watch("$psaRoot.Items[0].Timeout", DebuggerWatchEvaluationMode.Automatic);
        Assert.Equal(26, Assert.Single(watch.OutputObjects));
        Assert.False(events.TryPeek(out _));

        var drifted = await Open(properties, PausedPath);
        var replaced = await Watch("$($psaRoot.Items[0] = [pscustomobject]@{ Timeout = 26 }; 0)", DebuggerWatchEvaluationMode.Explicit);
        Assert.Empty(replaced.Errors);
        Assert.Null((await session.ApplyInspectorNestedNoteEditAsync(drifted, "99", token)).Snapshot);

        var afterResume = await Open(properties, "$.Direct.Timeout");
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, stop.StopId, token));
        var next = (await ReadAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
        Assert.NotEqual(stop.StopId, next.StopId);
        Assert.Null((await session.ApplyInspectorNestedNoteEditAsync(afterResume, "88", token)).Snapshot);
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, next.StopId, token));
        var complete = (await ReadAsync<ExecutionCompletedEvent>(events, token)).Summary;
        Assert.Empty(complete.Errors);
        Assert.Equal(new object[] { 26, 0, 90 }, complete.OutputObjects.Skip(1));

        async Task<InspectorNestedNoteDraft> Open(ObjectInspectionSnapshot snapshot, string path) => Assert.IsType<InspectorNestedNoteDraft>(
            await session.OpenInspectorNestedNoteEditAsync(root, snapshot, path, token));

        async Task<DebuggerWatchResult> Watch(string expression, DebuggerWatchEvaluationMode mode) => Assert.IsType<DebuggerWatchResult>(
            await session.TryEvaluatePausedWatchAsync(stop.StopId, expression, 0, mode, token));
    }

    [Fact]
    public async Task RebindingTheSelectedLocalRetiresItsDraftEvenWhenAnotherLocalStillReferencesTheObject()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        using var file = new PausedScript();
        await using var session = new PowerShellSession("paused-inspector-rebound-root");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(file.Path, file.StopLine, cancellationToken: token));
        var events = await session.ExecuteAsync(new($"& '{file.Path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File,
            SourcePath: file.Path), token);
        var stopped = (await ReadAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
        var local = Assert.Single(stopped.Locals, row => row.Name == "psaRoot");
        var original = Assert.IsType<PSObject>(local.RawValue);
        Assert.Same(original, Assert.Single(stopped.Locals, row => row.Name == "psaAlias").RawValue);
        var snapshot = Assert.IsType<ObjectInspectionSnapshot>(await session.InspectDebuggerLocalAsync(stopped, 0, local, token));
        var draft = Assert.IsType<InspectorNestedNoteDraft>(await session.OpenInspectorNestedNoteEditAsync(original, snapshot, PausedPath, token));

        var rebound = await Watch("$(Microsoft.PowerShell.Utility\\Set-Variable -Scope 1 -Name psaRoot -Value ([pscustomobject]@{ Direct = [pscustomobject]@{ Timeout = 72 } }); 0)",
            DebuggerWatchEvaluationMode.Explicit);
        Assert.Empty(rebound.Errors);
        Assert.Equal(72, Assert.Single((await Watch("$psaRoot.Direct.Timeout", DebuggerWatchEvaluationMode.Automatic)).OutputObjects));
        Assert.Equal(7, Assert.Single((await Watch("$psaAlias.Items[0].Timeout", DebuggerWatchEvaluationMode.Automatic)).OutputObjects));
        Assert.Null((await session.ApplyInspectorNestedNoteEditAsync(draft, "19", token)).Snapshot);
        Assert.Equal(7, Assert.Single((await Watch("$psaAlias.Items[0].Timeout", DebuggerWatchEvaluationMode.Automatic)).OutputObjects));

        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stopped.StopId, token));
        var summary = (await ReadAsync<ExecutionCompletedEvent>(events, token)).Summary;
        Assert.Empty(summary.Errors);
        Assert.Equal(new object[] { 72, 0, 90 }, summary.OutputObjects.Skip(1));

        async Task<DebuggerWatchResult> Watch(string expression, DebuggerWatchEvaluationMode mode) => Assert.IsType<DebuggerWatchResult>(
            await session.TryEvaluatePausedWatchAsync(stopped.StopId, expression, 0, mode, token));
    }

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

    private static async Task<T> ReadAsync<T>(ChannelReader<SessionEvent> events, CancellationToken token) where T : SessionEvent
    {
        await foreach (var item in events.ReadAllAsync(token))
            if (item is T result) return result;
        throw new InvalidOperationException($"No {typeof(T).Name} received.");
    }

    internal sealed class PausedScript : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-paused-inspector-");
        public PausedScript()
        {
            Path = System.IO.Path.Combine(_directory.FullName, "Station settings.ps1");
            var source = "function Invoke-StationInspection {\n    " + Source.Replace("\n", "\n    ", StringComparison.Ordinal) +
                "\n    $psaAlias = $psaRoot\n    " + Marker + "\n    $psaRoot.Direct.Timeout\n    $global:psaNestedGetterHits\n}\n" + """
                function Invoke-StationCaller {
                    $psaRoot = [pscustomobject]@{ Direct = [pscustomobject]@{ Timeout = 90 } }
                    Invoke-StationInspection
                    $psaRoot.Direct.Timeout
                }
                Invoke-StationCaller
                """;
            StopLine = source[..source.IndexOf(Marker, StringComparison.Ordinal)].Count(ch => ch == '\n') + 1;
            File.WriteAllText(Path, source);
        }
        public string Path { get; }
        public int StopLine { get; }
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
