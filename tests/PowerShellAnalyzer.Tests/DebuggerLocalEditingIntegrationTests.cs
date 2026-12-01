using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerLocalEditingIntegrationTests
{
    internal static readonly string ScriptPath = TestPaths.GetFixturePath("debugger-local-editing.ps1");
    internal const int StopLine = 8;

    [Fact]
    public async Task WritesTheVerifiedFrameWithoutEvaluatingTextOrPublishingConsoleOutput()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        await using var session = new PowerShellSession("edit-local");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, StopLine, cancellationToken: ct));
        var events = await session.ExecuteAsync(new ExecutionRequest(
            $"Set-Alias -Name 'Microsoft.PowerShell.Utility\\Get-Variable' -Value Write-Warning; & '{ScriptPath.Replace("'", "''", StringComparison.Ordinal)}'",
            ExecutionKind.File, ScriptPath, ScriptPath), ct);
        var stop = await ReadAsync<DebuggerStoppedEvent>();
        var initial = stop.StopInfo;
        Assert.Equal(0, initial.ActiveFrameIndex);
        var count = Local(initial, "count");
        Assert.True(initial.CallStack[0].HasVerifiedLocalScope);
        Assert.True(count.CanSetValue);
        Assert.True(Local(initial, "label").CanSetValue);
        Assert.False(Local(initial, "sequence").CanSetValue);
        Assert.False(Local(initial, "readOnlyValue").CanSetValue);
        Assert.False(Local(initial, "typedValue").CanSetValue);
        var caller = Assert.Single(initial.CallStack, frame => frame.FunctionName == "Invoke-EditCaller");
        Assert.False(Assert.Single(caller.Locals, local => local.Name == "count").CanSetValue);

        Assert.False((await session.SetDebuggerLocalValueAsync(initial, caller.Index, count, "42", ct)).WasApplied);
        Assert.False((await session.SetDebuggerLocalValueAsync(initial, 0, count with { }, "42", ct)).WasApplied);
        Assert.Contains("Int32", (await session.SetDebuggerLocalValueAsync(initial, 0, count, "1 + 2", ct)).Error);
        var updated = await session.SetDebuggerLocalValueAsync(initial, 0, count, "42", ct);
        Assert.True(updated.WasApplied, updated.Error);
        var refreshed = Assert.IsType<DebugStopInfo>(updated.RefreshedStop);
        Assert.Equal(initial.StopId, refreshed.StopId);
        Assert.Equal(42, Local(refreshed, "count").RawValue);
        Assert.False((await session.SetDebuggerLocalValueAsync(initial, 0, count, "45", ct)).WasApplied);
        const string literal = "$(throw 'executed')";
        updated = await session.SetDebuggerLocalValueAsync(initial, 0, Local(refreshed, "label"), literal, ct);
        Assert.True(updated.WasApplied, updated.Error);
        Assert.Equal(literal, Local(Assert.IsType<DebugStopInfo>(updated.RefreshedStop), "label").RawValue);
        Assert.False(events.TryPeek(out _));

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        var completed = await ReadAsync<ExecutionCompletedEvent>();
        Assert.Equal([42, literal, 100], completed.Summary.OutputObjects);
        Assert.Empty(completed.Summary.Errors);
        Assert.False((await session.SetDebuggerLocalValueAsync(initial, 0, count, "89", ct)).WasApplied);

        async Task<T> ReadAsync<T>() where T : SessionEvent
        {
            while (await events.WaitToReadAsync(ct))
            {
                while (events.TryRead(out var item))
                {
                    if (item is T match)
                    {
                        return match;
                    }
                }
            }
            throw new InvalidOperationException($"No {typeof(T).Name} received.");
        }
    }

    internal static DebugVariableInfo Local(DebugStopInfo stop, string name) =>
        Assert.Single(stop.Locals, local => local.Name == name);

    [Fact]
    public async Task DotSourcedFunctionDoesNotOfferWritesToBorrowedLocals()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("psa-local-edit-");
        var path = Path.Combine(directory.FullName, "dot-sourced.ps1");
        try
        {
            await File.WriteAllTextAsync(path, """
                function Borrow-CallerScope {
                    $value = 18
                    $value
                }
                function Invoke-Caller {
                    $value = 17
                    . Borrow-CallerScope
                    $value
                }
                Invoke-Caller
                """, ct);
            await using var session = new PowerShellSession("borrowed-locals");
            Assert.NotNull(await session.ToggleLineBreakpointAsync(path, 3, cancellationToken: ct));
            var events = await session.ExecuteAsync(new ExecutionRequest(
                $"& '{path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File, path, path), ct);
            var stops = 0;
            await foreach (var item in events.ReadAllAsync(ct))
            {
                if (item is DebuggerStoppedEvent { StopInfo: var stop })
                {
                    stops++;
                    Assert.Equal(3, stop.Line);
                    Assert.Equal("Borrow-CallerScope", stop.FunctionName);
                    Assert.DoesNotContain(stop.Locals, local => local is { Name: "value", CanSetValue: true });
                    await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
                }
                else if (item is ExecutionCompletedEvent completed)
                {
                    Assert.Equal([18, 18], completed.Summary.OutputObjects);
                    Assert.Empty(completed.Summary.Errors);
                }
            }
            Assert.Equal(1, stops);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
