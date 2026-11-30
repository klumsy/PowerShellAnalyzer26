using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedPlainLineBreakpointIntegrationTests
{
    [Theory]
    [InlineData("$a=1; $a=2")]
    [InlineData("$a=1\n$a=2")]
    public async Task CopiedPlainBreakpointPausesBeforeTheFirstAssignment(string assignments)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script($"$a = 0\n{assignments}\n$a\n");
        await using var workspace = new PowerShellSession("workspace plain breakpoint");
        var original = await workspace.AddLineBreakpointAsync(script.Path, 2, token);

        var (stops, summary) = await RunOwnedAsync(script, [original], token);

        var stop = Assert.Single(stops);
        Assert.Equal((script.Path, 2, 1), (stop.ScriptPath, stop.Line, stop.Column));
        var a = Assert.Single(stop.Locals, local => local.Name == "a");
        Assert.Equal(0, Assert.IsType<int>(a.RawValue));
        Assert.Equal(1, Assert.Single(stop.Breakpoints).HitCount);
        Assert.Equal(2, Assert.IsType<int>(Assert.Single(summary.OutputObjects)));
        Assert.Equal(original, Assert.Single(workspace.GetBreakpointSnapshot()));
    }

    [Theory]
    [InlineData("$a = 0\nif ($true) { $a=1; $a=2 } else { $a=3; $a=4 }\n$a\n", 2, 2)]
    [InlineData("$a = 0\nif ($false) { $a=1; $a=2 } else { $a=3; $a=4 }\n$a\n", 2, 4)]
    [InlineData("$a = 0\n1, 2 | ForEach-Object {\n    $a=$_; $a *= 10; $a\n}\n", 3, 10, 20)]
    public async Task CopiedPlainBreakpointMatchesNativeStops(string source, int line, params int[] expectedOutput)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script(source);
        await using var workspace = new PowerShellSession("native line breakpoint reference");
        var original = await workspace.AddLineBreakpointAsync(script.Path, line, token);
        Assert.Equal(0, original.Column);
        var (nativeStops, nativeSummary) = await RunNativeAsync(workspace, script, token);
        Assert.NotEmpty(nativeStops);
        Assert.Equal(expectedOutput, nativeSummary.OutputObjects.Cast<int>());
        Assert.All(nativeStops, stop => Assert.Equal(original.Id, Assert.Single(stop.Breakpoints).Id));
        var workspaceAfterNativeRun = Assert.Single(workspace.GetBreakpointSnapshot());

        var (ownedStops, ownedSummary) = await RunOwnedAsync(script, [original], token);

        Assert.Equal(nativeStops.Select(StopLocation), ownedStops.Select(StopLocation));
        Assert.Equal(expectedOutput, ownedSummary.OutputObjects.Cast<int>());
        Assert.Equal(workspaceAfterNativeRun, Assert.Single(workspace.GetBreakpointSnapshot()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopiedPlainBreakpointsRelocateLikeNativeBreakpoints(bool alsoCopyDestination)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("$a = 0\n# The SDK binds this line to the assignment below.\n$a=1\n$a\n");
        await using var workspace = new PowerShellSession("native line relocation reference");
        var originals = new List<BreakpointInfo> { await workspace.AddLineBreakpointAsync(script.Path, 2, token) };
        if (alsoCopyDestination)
        {
            originals.Add(await workspace.AddLineBreakpointAsync(script.Path, 3, token));
        }

        var (nativeStops, nativeSummary) = await RunNativeAsync(workspace, script, token);
        var native = Assert.Single(nativeStops);
        Assert.Equal((script.Path, 3, 1), (native.ScriptPath, native.Line, native.Column));
        Assert.Equal(originals.Select(point => point.Id).Order(), native.Breakpoints.Select(point => point.Id).Order());
        Assert.Equal(1, Assert.IsType<int>(Assert.Single(nativeSummary.OutputObjects)));
        var workspaceAfterNativeRun = workspace.GetBreakpointSnapshot();

        var (ownedStops, ownedSummary) = await RunOwnedAsync(script, originals, token);
        var owned = Assert.Single(ownedStops);
        Assert.Equal((native.ScriptPath, native.Line, native.Column), (owned.ScriptPath, owned.Line, owned.Column));
        Assert.Equal(native.Breakpoints.OrderBy(point => point.Line).Select(point => (point.Line, point.HitCount)),
            owned.Breakpoints.OrderBy(point => point.Line).Select(point => (point.Line, point.HitCount)));
        Assert.Equal(owned.Breakpoints.Count, owned.Breakpoints.Select(point => point.Id).Distinct().Count());
        Assert.Equal(1, Assert.IsType<int>(Assert.Single(ownedSummary.OutputObjects)));
        Assert.Equal(workspaceAfterNativeRun, workspace.GetBreakpointSnapshot());
    }

    private static (string Path, int Line, int Column, string Function, int HitCount) StopLocation(DebugStopInfo stop) =>
        (stop.ScriptPath, stop.Line, stop.Column, stop.FunctionName, Assert.Single(stop.Breakpoints).HitCount);

    private static async Task<(List<DebugStopInfo> Stops, ExecutionSummary Summary)> RunNativeAsync(
        PowerShellSession workspace, Script script, CancellationToken token)
    {
        var events = await workspace.ExecuteAsync(new ExecutionRequest(
            $"& '{script.Path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File,
            SourcePath: script.Path, StartInDebugger: true, ExpectedSavedFileText: script.Source), token);
        return await ContinueToCompletionAsync(events,
            id => workspace.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, id, token), token);
    }

    private static async Task<(List<DebugStopInfo> Stops, ExecutionSummary Summary)> RunOwnedAsync(
        Script script, IReadOnlyList<BreakpointInfo> originals, CancellationToken token)
    {
        var launcher = new OwnedScriptDebugLauncher(new ObjectInspectionService());
        var copies = originals.Select(point => new OwnedScriptBreakpoint(point.Line)).ToArray();
        await using var invocation = await launcher.LaunchAsync(script.Path, script.Source, copies, token);
        var (stops, summary) = await ContinueToCompletionAsync(invocation.Events,
            id => invocation.TryResumeAsync(id, DebugResumeActionKind.Continue).WaitAsync(token), token);

        Assert.NotEmpty(stops);
        Assert.Equal((script.Path, 1), (stops[0].ScriptPath, stops[0].Line));
        Assert.False(stops[0].WasOwnedScriptBreakpoint);
        Assert.Empty(stops[0].Breakpoints);
        var copiedStops = stops.Skip(1).ToList();
        Assert.All(copiedStops, stop =>
        {
            Assert.True(stop.WasOwnedScriptBreakpoint);
            Assert.All(stop.Breakpoints, hit =>
            {
                Assert.DoesNotContain(originals, point => point.Id == hit.Id);
                Assert.Contains(originals, point => point.Line == hit.Line);
                Assert.Equal(script.Path, hit.Path);
            });
            var frame = Assert.Single(stop.CallStack, frame => frame.Index == stop.ActiveFrameIndex);
            Assert.Equal((script.Path, script.Source), (frame.ScriptPath, frame.DataTips?.SourceText));
        });
        return (copiedStops, summary);
    }

    private static async Task<(List<DebugStopInfo> Stops, ExecutionSummary Summary)> ContinueToCompletionAsync(
        ChannelReader<SessionEvent> events, Func<long, Task<bool>> resume, CancellationToken token)
    {
        var stops = new List<DebugStopInfo>();
        var completions = new List<ExecutionCompletedEvent>();
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent stopped)
            {
                stops.Add(stopped.StopInfo);
                Assert.True(await resume(stopped.StopInfo.StopId));
            }
            else if (item is ExecutionCompletedEvent completed)
            {
                completions.Add(completed);
            }
        }

        var summary = Assert.Single(completions).Summary;
        Assert.Null(summary.DebugSourceError);
        Assert.Empty(summary.Errors);
        Assert.False(summary.WasStopped);
        return (stops, summary);
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }

    private sealed class Script : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-owned-plain-line-");

        public Script(string source)
        {
            Source = source;
            Path = System.IO.Path.Combine(_directory.FullName, "saved script.ps1");
            File.WriteAllText(Path, source);
        }

        public string Path { get; }
        public string Source { get; }
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
