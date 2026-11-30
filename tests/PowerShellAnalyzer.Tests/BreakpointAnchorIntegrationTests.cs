using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointAnchorIntegrationTests
{
    [Fact]
    public async Task SuppressedLineCannotBeReenabledAtItsFormerCoordinate()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        var directory = Directory.CreateTempSubdirectory("psa-binding-suppression-");
        try
        {
            var path = Path.Combine(directory.FullName, "suppressed.ps1");
            await File.WriteAllTextAsync(path, "'one'\n'unrelated'\n'last'", token);
            await using var session = new PowerShellSession("suppressed-source-binding");
            var breakpoint = await session.AddLineBreakpointAsync(path, 2, token);
            var invocation = $"& '{path.Replace("'", "''", StringComparison.Ordinal)}'";
            await CheckNoStopAsync(new ExecutionRequest(invocation, ExecutionKind.File, SourcePath: path,
                LineBreakpointTargets: [new(breakpoint.Id, null)]));
            var suspended = Assert.Single(session.GetBreakpointSnapshot());
            Assert.True(suspended.Enabled);
            Assert.True(suspended.IsBindingSuppressed);
            Assert.True(await session.SetBreakpointEnabledAsync(breakpoint.Id, false, token));
            Assert.False(Assert.Single(session.GetBreakpointSnapshot()).Enabled);

            await CheckNoStopAsync(new ExecutionRequest($"$null = Enable-PSBreakpoint -Id {breakpoint.Id}; {invocation}"));
            Assert.True(Assert.Single(session.GetBreakpointSnapshot()).Enabled);
            Assert.True(Assert.Single(session.GetBreakpointSnapshot()).IsBindingSuppressed);

            var reader = await session.ExecuteAsync(new ExecutionRequest(invocation, ExecutionKind.File, SourcePath: path,
                LineBreakpointTargets: [new(breakpoint.Id, 3)]), token);
            await foreach (var item in reader.ReadAllAsync(token))
            {
                if (item is DebuggerStoppedEvent stop)
                {
                    Assert.Equal(3, stop.StopInfo.Line);
                    Assert.Equal(breakpoint.Id, Assert.Single(stop.StopInfo.Breakpoints).Id);
                    await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
                    return;
                }
            }
            Assert.Fail("The replacement line did not stop.");

            async Task CheckNoStopAsync(ExecutionRequest request)
            {
                var events = await session.ExecuteAsync(request, token);
                await foreach (var item in events.ReadAllAsync(token))
                {
                    Assert.IsNotType<DebuggerStoppedEvent>(item);
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DirtyConditionalMoveIsTemporaryAndKeepsNativeIdAndAction()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        var directory = Directory.CreateTempSubdirectory("psa-breakpoint-bind-");
        try
        {
            var path = Path.Combine(directory.FullName, "binding.ps1");
            const string saved = "$item = 7\n\"target:$item\"\n'finished'";
            await File.WriteAllTextAsync(path, saved, token);
            await using var session = new PowerShellSession("conditional-source-binding");
            var breakpoint = await session.AddLineBreakpointAsync(path, 2, token);
            Assert.True(await session.SetLineBreakpointConditionAsync(breakpoint.Id, "$item -eq 7", token));

            var invocation = $"& '{path.Replace("'", "''", StringComparison.Ordinal)}'";
            var reader = await session.ExecuteAsync(new ExecutionRequest(invocation, ExecutionKind.File, SourcePath: path,
                StartInDebugger: true, FileTextOverride: $"# inserted\n{saved}", LineBreakpointTargets: [new(breakpoint.Id, 3)]), token);
            var dirty = await RunToStopAsync(reader);
            Assert.Equal(3, dirty.Line);
            Assert.Equal(breakpoint.Id, Assert.Single(dirty.Breakpoints).Id);
            Assert.Equal("$item -eq 7", Assert.Single(session.GetBreakpointSnapshot()).Condition);
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
            await DrainAsync(reader);
            Assert.Equal(2, Assert.Single(session.GetBreakpointSnapshot()).Line);

            var original = await session.ExecuteAsync(new ExecutionRequest(invocation), token);
            var onDisk = await RunToStopAsync(original);
            Assert.Equal(2, onDisk.Line);
            Assert.Equal(breakpoint.Id, Assert.Single(onDisk.Breakpoints).Id);
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
            await DrainAsync(original);

            async Task<DebugStopInfo> RunToStopAsync(System.Threading.Channels.ChannelReader<SessionEvent> events)
            {
                await foreach (var item in events.ReadAllAsync(token))
                {
                    if (item is DebuggerStoppedEvent stopped)
                    {
                        return stopped.StopInfo;
                    }
                }
                throw new InvalidOperationException("The intended breakpoint did not stop the engine.");
            }

            async Task DrainAsync(System.Threading.Channels.ChannelReader<SessionEvent> events)
            {
                await foreach (var item in events.ReadAllAsync(token))
                {
                    Assert.IsNotType<DebuggerStoppedEvent>(item);
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
