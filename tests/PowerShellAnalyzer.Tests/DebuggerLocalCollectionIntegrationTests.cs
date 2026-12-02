using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerLocalCollectionIntegrationTests
{
    internal static string ScriptPath => TestPaths.GetFixturePath("debugger-local-collections.ps1");
    internal const int StopLine = 12;

    [Fact]
    public async Task EditsNativeArrayAndMapSlotsWithoutTouchingAliasesOrCaller()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        await using var session = new PowerShellSession("edit-collections");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, StopLine, cancellationToken: ct));
        var events = await session.ExecuteAsync(new ExecutionRequest(
            $"& '{ScriptPath.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File, ScriptPath, ScriptPath), ct);
        var initial = (await ReadAsync<DebuggerStoppedEvent>()).StopInfo;
        Assert.Equal(0, initial.ActiveFrameIndex);
        Assert.True(initial.CallStack[0].HasVerifiedLocalScope);
        var samples = Local(initial, "samples");
        var settings = Local(initial, "settings");
        Assert.True(samples.CanEditCollection);
        Assert.True(settings.CanEditCollection);
        Assert.False(samples.CanSetValue);
        foreach (var excluded in new[] { "validated", "frozen", "tooLarge", "nested" })
            Assert.False(Local(initial, excluded).CanEditCollection, excluded);
        var caller = Assert.Single(initial.CallStack, frame => frame.FunctionName == "Invoke-CollectionCaller");
        Assert.False(Assert.Single(caller.Locals, local => local.Name == "settings").CanEditCollection);
        Assert.Null(await session.OpenDebuggerLocalCollectionAsync(initial, caller.Index, settings, ct));
        Assert.Null(await session.OpenDebuggerLocalCollectionAsync(initial, 0, settings with { }, ct));

        var arrayDraft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenDebuggerLocalCollectionAsync(initial, 0, samples, ct));
        var staleMapDraft = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenDebuggerLocalCollectionAsync(initial, 0, settings, ct));
        Assert.Equal(["12", "17", "21"], arrayDraft.Items);
        var values = new InspectorCollectionEditSubmission(["21", "12", "34", "8"]);
        Assert.False((await session.ApplyDebuggerLocalCollectionAsync(arrayDraft with { }, values, ct)).WasApplied);
        Assert.Contains("Int32", (await session.ApplyDebuggerLocalCollectionAsync(arrayDraft, new(["Get-Date"]), ct)).Error);
        var changed = await session.ApplyDebuggerLocalCollectionAsync(arrayDraft, values, ct);
        Assert.True(changed.WasApplied, changed.Error);
        var refreshed = Assert.IsType<DebugStopInfo>(changed.RefreshedStop);
        Assert.Equal(initial.StopId, refreshed.StopId);
        Assert.Equal([21, 12, 34, 8], Unwrap<int[]>(Local(refreshed, "samples").RawValue));
        Assert.Equal([12, 17, 21], Unwrap<int[]>(Local(refreshed, "arrayAlias").RawValue));
        Assert.Null(await session.OpenDebuggerLocalCollectionAsync(initial, 0, samples, ct));
        Assert.False((await session.ApplyDebuggerLocalCollectionAsync(staleMapDraft, new([], []), ct)).WasApplied);

        var map = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenDebuggerLocalCollectionAsync(initial, 0, Local(refreshed, "settings"), ct));
        Assert.Equal(["Mode", "Level"], map.Keys);
        var rows = new InspectorCollectionEditSubmission([], [
            new("Stage", "$(throw 'evaluated')", 0),
            new("Level", "8", 1),
            new("Enabled", "true", null, "Boolean")
        ]);
        var discarded = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenDebuggerLocalCollectionAsync(initial, 0, Local(refreshed, "settings"), ct));
        session.DiscardDebuggerLocalCollection(discarded);
        Assert.False((await session.ApplyDebuggerLocalCollectionAsync(discarded, rows, ct)).WasApplied);
        var mapChanged = await session.ApplyDebuggerLocalCollectionAsync(map, rows, ct);
        Assert.True(mapChanged.WasApplied, mapChanged.Error);
        var after = Assert.IsType<DebugStopInfo>(mapChanged.RefreshedStop);
        var editedMap = Unwrap<System.Collections.Specialized.OrderedDictionary>(Local(after, "settings").RawValue);
        Assert.True(Assert.IsType<bool>(editedMap["Enabled"]));
        Assert.Equal(8, editedMap["Level"]);
        Assert.False(events.TryPeek(out _));

        var staleAlias = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenDebuggerLocalCollectionAsync(initial, 0, Local(after, "arrayAlias"), ct));
        Unwrap<int[]>(Local(after, "arrayAlias").RawValue)[1] = 18;
        Assert.False((await session.ApplyDebuggerLocalCollectionAsync(staleAlias, new(["99"]), ct)).WasApplied);
        Assert.Null(await session.OpenDebuggerLocalCollectionAsync(initial, 0, Local(after, "arrayAlias"), ct));

        var queue = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenDebuggerLocalCollectionAsync(initial, 0, Local(after, "queue"), ct));
        Assert.Equal(["String", "Int32", "Boolean"], queue.ItemTypes!.Select(type => type.Name));
        var duplicate = new InspectorCollectionEditSubmission([], MixedArrayEntries: [new("true", 2), new("false", 2)]);
        Assert.False((await session.ApplyDebuggerLocalCollectionAsync(queue, duplicate, ct)).WasApplied);
        var mixed = new InspectorCollectionEditSubmission([], MixedArrayEntries:
            [new("false", 2), new("ship", 0), new("29", 1), new("3.5", null, "Decimal")]);
        var queueChanged = await session.ApplyDebuggerLocalCollectionAsync(queue, mixed, ct);
        Assert.True(queueChanged.WasApplied, queueChanged.Error);
        var lastSnapshot = Assert.IsType<DebugStopInfo>(queueChanged.RefreshedStop);
        Assert.Equal([false, "ship", 29, 3.5m], Unwrap<object[]>(Local(lastSnapshot, "queue").RawValue));
        var draftAtResume = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenDebuggerLocalCollectionAsync(initial, 0, Local(lastSnapshot, "settings"), ct));

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        var completed = await ReadAsync<ExecutionCompletedEvent>();
        Assert.Empty(completed.Summary.Errors);
        Assert.Equal(["Int32[]:21,12,34,8", "Int32[]:12,18,21",
            "OrderedDictionary:Stage,Level,Enabled:$(throw 'evaluated'),8,True",
            "OrderedDictionary:Mode,Level:draft,3", "Object[]:False,ship,29,3.5",
            "Object[]:review,7,True", "caller"], completed.Summary.OutputObjects.Select(Unwrap<string>));
        Assert.False((await session.ApplyDebuggerLocalCollectionAsync(draftAtResume, rows, ct)).WasApplied);

        async Task<T> ReadAsync<T>() where T : SessionEvent
        {
            while (await events.WaitToReadAsync(ct))
            {
                while (events.TryRead(out var item))
                    if (item is T match) return match;
            }
            throw new InvalidOperationException($"No {typeof(T).Name} received.");
        }
    }

    private static DebugVariableInfo Local(DebugStopInfo stop, string name) =>
        Assert.Single(stop.Locals, local => local.Name == name);

    private static T Unwrap<T>(object? value) => Assert.IsType<T>(value is PSObject wrapper ? wrapper.BaseObject : value);
}
