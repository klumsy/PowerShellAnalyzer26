using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerCallerScopeTests
{
    private static readonly string ScriptPath = TestPaths.GetFixturePath("debugger-local-scope-boundaries.ps1");

    [Theory]
    [InlineData(7, "Invoke-DotCaller", 3, true)]
    [InlineData(7, "Invoke-DotCaller", 3, false)]
    [InlineData(22, "Invoke-ModuleCaller", 900, true)]
    [InlineData(22, "Invoke-ModuleCaller", 900, false)]
    public async Task UnverifiedCallerCannotEvaluateCodeInAnUnrelatedNumericScope(int line, string function, int callerValue, bool watch)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var session = new PowerShellSession("caller-evaluation");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, line, cancellationToken: token));
        var escaped = ScriptPath.Replace("'", "''", StringComparison.Ordinal);
        var events = await session.ExecuteAsync(new ExecutionRequest(
            $"$global:psaCallerEvaluationSentinel = 0\n& '{escaped}'", ExecutionKind.File, SourcePath: ScriptPath), token);
        var stop = (await ReadAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
        Assert.Equal(line, stop.Line);
        var caller = Assert.Single(stop.CallStack, frame => frame.FunctionName == function);
        Assert.False(caller.HasVerifiedLocalScope);
        Assert.NotEqual(stop.ActiveFrameIndex, caller.Index);

        var stored = Assert.IsType<DebuggerWatchResult>(await session.TryEvaluatePausedWatchAsync(stop.StopId, "$scopeProbe",
            caller.Index, DebuggerWatchEvaluationMode.Automatic, token));
        Assert.Empty(stored.Errors);
        if (!stored.RequiresExplicitEvaluation)
        {
            Assert.Equal(callerValue, Assert.Single(stored.OutputObjects));
        }

        if (watch)
        {
            var result = Assert.IsType<DebuggerWatchResult>(await session.TryEvaluatePausedWatchAsync(stop.StopId,
                "$($global:psaCallerEvaluationSentinel = 1; $scopeProbe)", caller.Index, DebuggerWatchEvaluationMode.Explicit, token));
            Assert.Empty(result.OutputObjects);
            Assert.Contains("could not verify the selected caller", Assert.Single(result.Errors), StringComparison.Ordinal);
        }
        else
        {
            var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, caller.Index,
                "$global:psaCallerEvaluationSentinel = 2; $scopeProbe");
            Assert.True(await session.TryExecuteDebuggerCommandAsync(request, token));
            var completed = await ReadAsync<DebuggerCommandCompletedEvent>(events, token);
            Assert.Equal(request.SubmissionId, completed.SubmissionId);
            Assert.Equal(stop.StopId, completed.StopId);
            var result = Assert.IsType<ExecutionSummary>(completed.Summary);
            Assert.Empty(result.OutputObjects);
            Assert.Contains("could not verify the selected caller", Assert.Single(result.Errors), StringComparison.Ordinal);
        }

        var active = Assert.IsType<DebuggerWatchResult>(await session.TryEvaluatePausedWatchAsync(stop.StopId,
            "$global:psaCallerEvaluationSentinel", stop.ActiveFrameIndex, DebuggerWatchEvaluationMode.Explicit, token));
        Assert.Empty(active.Errors);
        Assert.Equal(0, Assert.Single(active.OutputObjects));
        var step = await session.ExecuteDebuggerCommandAsync("v", caller.Index, token);
        Assert.Equal(DebugResumeActionKind.StepOver, step.DebuggerResumeAction);
        var next = (await ReadAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
        Assert.NotEqual(stop.StopId, next.StopId);
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, next.StopId, token));
        Assert.False((await ReadAsync<ExecutionCompletedEvent>(events, token)).Summary.WasStopped);
    }

    [AvaloniaFact]
    public async Task DebuggerExplainsUnverifiedCallerWithoutChangingTheNativeStop()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var token = TestContext.Current.CancellationToken;
        await vm.OpenDocumentFromPathAsync(ScriptPath, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(ScriptPath, 7, cancellationToken: token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.CurrentExecutionLine == 7);
        var stop = runspace.CurrentDebuggerStop!;
        var caller = Assert.Single(runspace.CallStackFrames, frame => frame.FunctionName == "Invoke-DotCaller");
        Assert.False(caller.FrameInfo.HasVerifiedLocalScope);
        runspace.SelectedCallStackFrame = caller;
        shell.Window.SetInspectorPaneWidth(410);
        shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        runspace.WatchExpressionInput = "$scopeProbe";
        await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        var entry = Assert.Single(runspace.WatchEntries);
        Assert.Equal(DebuggerWatchEvaluationState.Error, entry.EvaluationState);
        Assert.Contains("could not verify the selected caller", entry.DisplayValue, StringComparison.Ordinal);

        runspace.CommandText = "$scopeProbe";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.ConsoleTranscript.Contains("could not verify the selected caller", StringComparison.Ordinal));
        Assert.Equal(stop.StopId, runspace.CurrentDebuggerStop?.StopId);
        Assert.Equal(7, vm.SelectedDocument!.CurrentExecutionLine);
        Assert.Same(caller, runspace.SelectedCallStackFrame);
        Assert.True(shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-unverified-caller-evaluation.png", shell.ContentRoot)));

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    private static async Task<T> ReadAsync<T>(ChannelReader<SessionEvent> events, CancellationToken token) where T : SessionEvent
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is T match)
            {
                return match;
            }
        }

        throw new InvalidOperationException($"The pipeline ended before {typeof(T).Name}.");
    }
}
