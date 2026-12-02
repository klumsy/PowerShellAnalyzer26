using System.Management.Automation;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebugSelectionTests
{
    [Theory]
    [InlineData("Write-Output |[1, 2]|", false)]
    [InlineData("if ($true) { |Write-Output 42| }", false)]
    [InlineData("Write-Output |1|", false)]
    [InlineData("param($Name)\n|Write-Output 42|", false)]
    [InlineData("using module './unavailable.psm1'\n|Write-Output 42|", false)]
    [InlineData("#requires -Version 7\n|Write-Output 42|", false)]
    [InlineData("trap { continue }\n|Write-Output 42|", false)]
    [InlineData("|# words only|", false)]
    [InlineData("$before = 0; |$selected = 1; $selected++|; $after = 2", true)]
    [InlineData("$before = 0\n|#region @1\n    Write-Output 42\n#endregion|", true)]
    public async Task PlansOnlyCompleteTopLevelStatements(string marked, bool valid)
    {
        var start = marked.IndexOf('|');
        var end = marked.LastIndexOf('|');
        var source = marked.Remove(end, 1).Remove(start, 1);
        var plan = await new PowerShellScriptParseService().PrepareDebugSelectionAsync(source, Path.GetFullPath("Fixture.ps1"),
            start, end - start - 1, TestContext.Current.CancellationToken);
        if (valid)
            Assert.Equal(marked[(start + 1)..end], Assert.IsType<NativeDebugSelectionPlan>(plan).SelectedText);
        else
            Assert.Null(plan);
    }

    [Fact]
    public async Task RebindsTheSameNativeActionsAndCountsAcrossSelectionsAndTheNormalFile()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-debug-selection-bindings-");
        var path = Path.Combine(directory.FullName, "sequence.ps1");
        const string source = "# original source\n'prefix'\n$reading = 40\n$reading += 2\n$reading\n'suffix'";
        await File.WriteAllTextAsync(path, source, token);
        try
        {
            await using var session = new PowerShellSession("selection-native-bindings");
            session.NativeRunspace.SessionStateProxy.SetVariable("psaSelectionHits", 0);
            var debugger = session.NativeRunspace.Debugger;
            var prefix = debugger.SetLineBreakpoint(path, 2, 0, null);
            var action = ScriptBlock.Create("$global:psaSelectionHits++; break");
            var inside = debugger.SetLineBreakpoint(path, 5, 0, action);
            var start = source.IndexOf("$reading", StringComparison.Ordinal);
            var length = source.LastIndexOf('\n') - start;
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var plan = Assert.IsType<NativeDebugSelectionPlan>(await new PowerShellScriptParseService()
                    .PrepareDebugSelectionAsync(source, path, start, length, token));
                var stream = await session.ExecuteAsync(new(plan.SelectedText, ExecutionKind.File, SourcePath: path,
                    AddToHistory: false, StartInDebugger: true, FileTextOverride: source, StepAtEntry: true) { DebugSelection = plan }, token);
                Assert.Empty((await ContinueAtAsync(stream, 3)).Breakpoints);
                var hit = Assert.Single((await ContinueAtAsync(stream, 5)).Breakpoints);
                Assert.Equal(inside.Id, hit.Id);
                Assert.Equal(attempt, hit.HitCount);
                await AssertOutputAsync(stream, [42]);
                Assert.Same(inside, debugger.GetBreakpoint(inside.Id));
                Assert.Same(action, inside.Action);
                Assert.Equal(0, prefix.HitCount);
            }

            var full = await session.ExecuteAsync(new("& 'original'", ExecutionKind.File, SourcePath: path,
                StartInDebugger: true, ExpectedSavedFileText: source), token);
            Assert.Equal(prefix.Id, Assert.Single((await ContinueAtAsync(full, 2)).Breakpoints).Id);
            Assert.Equal(inside.Id, Assert.Single((await ContinueAtAsync(full, 5)).Breakpoints).Id);
            await AssertOutputAsync(full, ["prefix", 42, "suffix"]);
            Assert.Same(inside, debugger.GetBreakpoint(inside.Id));
            Assert.Equal(3, inside.HitCount);
            Assert.Equal(3, session.NativeRunspace.SessionStateProxy.GetVariable("psaSelectionHits"));

            async Task<DebugStopInfo> ContinueAtAsync(ChannelReader<SessionEvent> stream, int line)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(12));
                while (await stream.WaitToReadAsync(deadline.Token))
                {
                    while (stream.TryRead(out var entry))
                    {
                        Assert.IsNotType<ErrorReceivedEvent>(entry);
                        if (entry is not DebuggerStoppedEvent stop) continue;
                        Assert.Equal((path, line), (stop.StopInfo.ScriptPath, stop.StopInfo.Line));
                        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stop.StopInfo.StopId, deadline.Token));
                        return stop.StopInfo;
                    }
                }
                throw new InvalidOperationException($"PowerShell completed without the expected stop at line {line}.");
            }

            async Task AssertOutputAsync(ChannelReader<SessionEvent> stream, object[] expected)
            {
                ExecutionSummary? summary = null;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(12));
                await foreach (var entry in stream.ReadAllAsync(deadline.Token))
                {
                    Assert.IsNotType<ErrorReceivedEvent>(entry);
                    Assert.IsNotType<DebuggerStoppedEvent>(entry);
                    if (entry is ExecutionCompletedEvent completed) summary = completed.Summary;
                }
                Assert.Equal(expected, Assert.IsType<ExecutionSummary>(summary).OutputObjects);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
