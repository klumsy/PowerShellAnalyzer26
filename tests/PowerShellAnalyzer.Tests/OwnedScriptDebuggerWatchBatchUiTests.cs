using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EvalAllRunsEnabledWatchesInOrderAndCanCancelWithoutResuming(bool cancel)
    {
        using var files = new ScriptFile("'ordinary script output'\n");
        var witness = Path.Combine(Path.GetDirectoryName(files.Path)!, "watch-order");
        var literal = witness.Replace("'", "''", StringComparison.Ordinal);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        AddWatch("A", 11);
        AddWatch("X", 99);
        AddWatch("B", 22, wait: cancel);
        AddWatch("C", 33);
        var (first, disabled, second, third) = (debugger.Watches[0], debugger.Watches[1], debugger.Watches[2], debugger.Watches[3]);
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Watches.All(watch => watch.State == "Manual only"));
        var stop = debugger.StopId;
        Click(window, Button(window, "OwnedDebugWatchTab"));
        debugger.SelectedWatch = disabled;
        debugger.SetWatchEnabled(disabled, false);
        Assert.False(File.Exists(witness));
        var all = Button(window, "OwnedDebugEvaluateAllWatches");
        var eval = Button(window, "OwnedDebugEvaluateWatch");
        await UiTestHost.WaitForAsync(() => all.IsEffectivelyEnabled && all.Bounds.Width > 0);
        Assert.False(eval.IsEffectivelyEnabled); // A disabled selection does not disable the batch.
        Assert.Equal(new Size(640, 480), window.ClientSize);
        var watchTab = Button(window, "OwnedDebugWatchTab");
        Assert.True(watchTab.TranslatePoint(new(watchTab.Bounds.Width, 0), window)!.Value.X <
            all.TranslatePoint(default, window)!.Value.X);
        Click(window, all);
        if (cancel)
        {
            await UiTestHost.WaitForAsync(() => File.Exists(witness) && File.ReadAllText(witness) == "AB" &&
                Equals(eval.Content, "Cancel Eval") && eval.IsEffectivelyEnabled);
            Assert.Contains("2 of 3", debugger.WatchAvailability);
            Assert.Equal("Evaluating", second.State);
            Assert.Equal("Manual only", third.State);
            Assert.False(all.IsEffectivelyEnabled);
            Assert.False(Button(window, "OwnedDebugContinue").IsEffectivelyEnabled);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-debugger-watch-batch-640.png", shell.ContentRoot)));
            PressWatchKey(window, Key.F5, PhysicalKey.F5, RawInputModifiers.Shift);
        }

        await UiTestHost.WaitForAsync(() => debugger.CanResume && first.State == "Evaluated", timeoutMs: 5000);
        Assert.Equal(stop, debugger.StopId);
        Assert.Same(disabled, debugger.SelectedWatch);
        Assert.DoesNotContain("ordinary script output", debugger.Output);
        Assert.Equal(cancel ? "AB" : "ABC", File.ReadAllText(witness));
        Assert.Equal("11", first.Value);
        Assert.Equal("Disabled", disabled.State);
        Assert.Equal(cancel ? "Canceled" : "Evaluated", second.State);
        Assert.Equal(cancel ? "Manual only" : "Evaluated", third.State);
        if (!cancel)
        {
            Assert.Equal("22", second.Value);
            Assert.Equal("33", third.Value);
        }

        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("ordinary script output", debugger.Output);

        void AddWatch(string marker, int value, bool wait = false)
        {
            var pause = wait ? "Microsoft.PowerShell.Utility\\Start-Sleep -Seconds 15; " : "";
            debugger.WatchExpression = $"$([System.IO.File]::AppendAllText('{literal}', '{marker}'); {pause}{value})";
            debugger.AddWatch();
        }
    }

    [AvaloniaTheory]
    [InlineData("cancel rejected")]
    [InlineData("frame round trip")]
    public async Task AnInterruptedBatchKeepsTheStopReservedAndNeverStartsAnotherWatch(string transition)
    {
        using var files = new ScriptFile("'target'\n");
        var explicitRead = new TaskCompletionSource<OwnedDebuggerWatchValue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<(long Stop, int Frame, string Expression)>();
        (long Stop, Guid Id)? interruption = null;
        var launcher = new ControlledLauncher
        {
            ReadWatch = (stop, frame, expression, mode, _) =>
            {
                if (mode == DebuggerWatchEvaluationMode.Explicit)
                {
                    requests.Add((stop, frame, expression));
                    return explicitRead.Task;
                }
                return Task.FromResult<OwnedDebuggerWatchValue?>(new($"stored-{frame}", OwnedDebuggerWatchValueKind.Value));
            },
            InterruptWatch = (stop, id) =>
            {
                interruption = (stop, id);
                return Task.FromResult(false);
            }
        };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (_, debugger) = OpenOwned(shell.Window);
        foreach (var expression in new[] { "$first", "$second" })
        {
            debugger.WatchExpression = expression;
            debugger.AddWatch();
        }
        debugger.IsWatchPaneOpen = true;
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", []) { HasVerifiedLocalScope = true };
        var caller = new DebugCallStackFrameInfo(1, "Caller", files.Path, 1, 1, "", []) { HasVerifiedLocalScope = true };
        launcher.SendStop(new(files.Path, 1, 1, "Active", "Active", 0, [], [active, caller], []) { StopId = 64 });
        await UiTestHost.WaitForAsync(() => debugger.CanEvaluateAllWatches);
        var callerFrame = debugger.Frames.Single(frame => frame.Index == 1);
        debugger.SelectedFrame = callerFrame;
        var batch = debugger.EvaluateAllWatchesAsync();
        Assert.Equal((64L, 1, "$first"), Assert.Single(requests));
        Assert.False(debugger.CanResume);
        if (transition == "cancel rejected")
        {
            await debugger.InterruptWatchAsync();
            Assert.Equal((64L, launcher.LastExplicitWatchEvaluationId), interruption);
            Assert.NotEqual(Guid.Empty, launcher.LastExplicitWatchEvaluationId);
            Assert.Contains("Remaining watches will be skipped", debugger.WatchAvailability);
        }
        else
        {
            debugger.SelectedFrame = debugger.Frames.Single(frame => frame.Index == 0);
            debugger.SelectedFrame = callerFrame;
            Assert.Contains("Frame changed", debugger.WatchAvailability);
        }

        await debugger.ResumeAsync(DebugResumeActionKind.StepOver);
        Assert.False(launcher.ResumeId.Task.IsCompleted);
        Assert.False(debugger.CanEvaluateAllWatches);
        explicitRead.SetResult(new("completed-explicitly", OwnedDebuggerWatchValueKind.Value));
        await batch;
        Assert.True(debugger.CanResume);
        Assert.Equal(64, debugger.StopId);
        Assert.Same(callerFrame, debugger.SelectedFrame);
        Assert.Single(requests);
        Assert.Equal(transition == "cancel rejected" ? "completed-explicitly" : "stored-1", debugger.Watches[0].Value);
        Assert.Equal("stored-1", debugger.Watches[1].Value);
    }
}
