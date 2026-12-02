using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptLocalEditingIntegrationTests
{
    internal static string ScriptPath => TestPaths.GetFixturePath("debugger-edit-script-locals.ps1");
    internal const int StopLine = 8;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditsOwnedScriptScopeAndRefreshesExactScalarTypes(bool capturedFile)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        await using var session = new PowerShellSession("script-local-edits");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, StopLine, cancellationToken: token));
        var command = $"& '{ScriptPath.Replace("'", "''", StringComparison.Ordinal)}'";
        var expected = capturedFile ? await File.ReadAllTextAsync(ScriptPath, token) : null;
        var events = await session.ExecuteAsync(new ExecutionRequest(command, ExecutionKind.File, ScriptPath, ScriptPath,
            ExpectedSavedFileText: expected, StartInDebugger: capturedFile), token);
        var stop = (await FindAsync<DebuggerStoppedEvent>()).StopInfo;
        var scope = stop;
        Assert.Equal(StopLine, stop.Line);
        Assert.True(stop.CallStack[0].HasVerifiedLocalScope);
        Assert.Equal(0, stop.ActiveFrameIndex);

        var rate = Local(scope, "rate");
        Assert.False(Local(scope, "bounded").CanSetValue);
        Assert.True(rate.CanSetValue, $"Named slot at {stop.FunctionName} / {stop.InvocationName}");
        Assert.False((await session.SetDebuggerLocalValueAsync(stop, 0, rate with { }, "12", token)).WasApplied);
        Assert.False((await session.SetDebuggerLocalValueAsync(stop, 0, rate, "1 + 2", token)).WasApplied);
        await EditAsync("rate", "12");
        Assert.False((await session.SetDebuggerLocalValueAsync(stop, 0, rate, "15", token)).WasApplied);
        await EditAsync("stamp", "2026-12-02T20:30:00.0000000+00:00"); // Same instant, different offset.
        await EditAsync("waitTime", "00:01:45");
        await EditAsync("stationId", "f813ad5b-6f65-44d5-8586-e40521900af9");
        await EditAsync("utc", "2026-12-02T12:30:00.0000000"); // Same clock value, different DateTimeKind.
        var collection = Assert.IsType<InspectorCollectionEditDraft>(
            await session.OpenDebuggerLocalCollectionAsync(stop, 0, Local(scope, "readings"), token));
        var updatedCollection = await session.ApplyDebuggerLocalCollectionAsync(collection, new(["13", "8", "5"]), token);
        Assert.True(updatedCollection.WasApplied, updatedCollection.Error);
        Assert.Equal(stop.Breakpoints, scope.Breakpoints);
        Assert.False(events.TryPeek(out _));

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
        var completed = (await FindAsync<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(completed.Errors);
        var output = completed.OutputObjects.Select(value => value is PSObject wrapper ? wrapper.BaseObject : value).ToArray();
        Assert.Equal(12, output[0]);
        Assert.Equal(TimeSpan.Zero, Assert.IsType<DateTimeOffset>(output[1]).Offset);
        Assert.Equal(TimeSpan.FromSeconds(105), output[2]);
        Assert.Equal(Guid.Parse("f813ad5b-6f65-44d5-8586-e40521900af9"), Assert.IsType<Guid>(output[3]));
        Assert.Equal(DateTimeKind.Unspecified, Assert.IsType<DateTime>(output[4]).Kind);
        Assert.Equal("13,8,5", output[5]);

        async Task EditAsync(string name, string text)
        {
            var target = Local(scope, name);
            Assert.True(target.CanSetValue, name);
            var edit = await session.SetDebuggerLocalValueAsync(stop, 0, target, text, token);
            Assert.True(edit.WasApplied, edit.Error);
            scope = Assert.IsType<DebugStopInfo>(edit.RefreshedStop);
            Assert.Equal(stop.StopId, scope.StopId);
            Assert.Equal(StopLine, scope.Line);
        }

        async Task<T> FindAsync<T>() where T : SessionEvent
        {
            while (await events.WaitToReadAsync(token))
                while (events.TryRead(out var current))
                    if (current is T found) return found;
            throw new InvalidOperationException($"No {typeof(T).Name} received.");
        }
    }

    [Fact]
    public async Task DotSourcedFileDoesNotGrantWritesToTheBorrowedScope()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        await using var session = new PowerShellSession("borrowed-script-locals");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, StopLine, cancellationToken: token));
        var command = $". '{ScriptPath.Replace("'", "''", StringComparison.Ordinal)}'";
        var events = await session.ExecuteAsync(new ExecutionRequest(command, ExecutionKind.File, ScriptPath, ScriptPath), token);
        var verified = false;
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent { StopInfo: var stop })
            {
                Assert.False(Local(stop, "rate").CanSetValue);
                Assert.False(Local(stop, "readings").CanEditCollection);
                Assert.False((await session.SetDebuggerLocalValueAsync(stop, 0, Local(stop, "rate"), "19", token)).WasApplied);
                Assert.Null(await session.OpenDebuggerLocalCollectionAsync(stop, 0, Local(stop, "readings"), token));
                await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
            }
            else if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
                Assert.Equal(7, completed.Summary.OutputObjects[0]);
                verified = true;
            }
        }
        Assert.True(verified);
    }

    private static DebugVariableInfo Local(DebugStopInfo scope, string name) =>
        Assert.Single(scope.Locals, local => local.Name == name);
}
