using System.Threading.Channels;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchRequestTests
{
    [Fact]
    public void ReplacingCapturedWatchValuesDoesNotCallUserEquality()
    {
        var oldValue = new WatchEqualityTrap();
        var newValue = new WatchEqualityTrap();
        var row = new DebuggerWatchEntryViewModel("$probe") { RawValue = oldValue };

        row.RawValue = newValue;
        Assert.Same(newValue, row.RawValue);
    }

    private sealed class WatchEqualityTrap
    {
        public override bool Equals(object? obj) => throw new InvalidOperationException("Watch invoked user equality.");
        public override int GetHashCode() => 0;
    }

    [AvaloniaFact]
    public async Task DisposingWorkbenchDoesNotApplyQueuedRunspaceEvents()
    {
        var session = new ControlledSession();
        var vm = await InitializeAsync(session);
        var runspace = vm.SelectedRunspace!;
        await StartExecutionAsync(vm);

        session.StopAt(10);
        var disposal = vm.DisposeAsync().AsTask();
        Assert.Same(disposal, vm.DisposeAsync().AsTask());
        await disposal;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

        Assert.False(runspace.IsDebuggerStopped);
        Assert.Empty(runspace.CallStackFrames);
    }

    [AvaloniaTheory]
    [InlineData("frame")]
    [InlineData("stop")]
    [InlineData("resume")]
    [InlineData("runspace")]
    [InlineData("dismiss")]
    [InlineData("expression")]
    public async Task QuickWatchDiscardsLateRepliesAndCannotPinThem(string change)
    {
        var session = new ControlledSession();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IPowerShellSessionManager>(session));
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        await StartExecutionAsync(vm);
        session.StopAt(10);
        await UiTestHost.WaitForAsync(() => vm.CanOpenQuickWatch);

        OpenQuickWatch();
        var quickWatch = Assert.IsType<QuickWatchViewModel>(vm.QuickWatch);
        quickWatch.Expression = "$candidate";
        Assert.False(session.HasUnreadRequests);
        Assert.False(quickWatch.PinCommand.CanExecute(null));
        var task = quickWatch.EvaluateCommand.ExecuteAsync(null);
        var old = await session.NextRequestAsync("$candidate", 0, DebuggerWatchEvaluationMode.Explicit);

        switch (change)
        {
            case "frame":
                var frame = runspace.SelectedCallStackFrame;
                runspace.SelectedCallStackFrame = runspace.CallStackFrames[1];
                runspace.SelectedCallStackFrame = frame;
                break;
            case "stop":
                session.StopAt(20);
                await UiTestHost.WaitForAsync(() => vm.QuickWatch is null);
                break;
            case "resume":
                await vm.ContinueDebugCommand.ExecuteAsync(null);
                Assert.True(runspace.IsDebuggerStopped); // The engine has not published its resumed event.
                Assert.False(vm.CanOpenQuickWatch);
                break;
            case "runspace":
                await vm.NewRunspaceCommand.ExecuteAsync(null);
                Assert.NotSame(runspace, vm.SelectedRunspace);
                vm.SelectedRunspace = runspace;
                break;
            case "dismiss":
                var window = Assert.Single(shell.Window.OwnedWindows.OfType<QuickWatchWindow>());
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                break;
            case "expression":
                quickWatch.Expression = "$replacement";
                quickWatch.Expression = "$candidate";
                break;
        }

        QuickWatchViewModel? replacement = null;
        if (change != "expression")
        {
            Assert.Null(vm.QuickWatch);
            Assert.Empty(shell.Window.OwnedWindows.OfType<QuickWatchWindow>());
            if (change != "resume")
            {
                OpenQuickWatch();
                replacement = Assert.IsType<QuickWatchViewModel>(vm.QuickWatch);
                Assert.NotSame(quickWatch, replacement);
            }
        }

        await old.ReplyAsync(42);
        await task;
        Assert.Null(quickWatch.Result);
        Assert.False(quickWatch.PinCommand.CanExecute(null));
        Assert.Null(replacement?.Result);
        Assert.Empty(runspace.WatchEntries);
        Assert.False(session.HasUnreadRequests);

        void OpenQuickWatch()
        {
            shell.Window.Focus();
            shell.Window.KeyPress(Key.F9, RawInputModifiers.Shift, PhysicalKey.F9, null);
        }
    }

    [AvaloniaFact]
    public async Task QuickWatchPinUpdatesExistingRowWithoutReevaluatingOrReplacingDraft()
    {
        var session = new ControlledSession();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IPowerShellSessionManager>(session));
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        await StartExecutionAsync(vm);
        session.StopAt(10);
        await UiTestHost.WaitForAsync(() => vm.CanOpenQuickWatch);
        var entry = AddWatch(runspace, "$existing");
        var olderRefresh = vm.RefreshWatchEntryCommand.ExecuteAsync(entry);
        var old = await session.NextRequestAsync(entry.Expression, 0, DebuggerWatchEvaluationMode.Explicit);
        vm.EditWatchEntryCommand.Execute(entry);
        runspace.WatchExpressionInput = "$draft";

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F9, RawInputModifiers.Shift, PhysicalKey.F9, null);
        var quickWatch = Assert.IsType<QuickWatchViewModel>(vm.QuickWatch);
        quickWatch.Expression = entry.Expression;
        var evaluate = quickWatch.EvaluateCommand.ExecuteAsync(null);
        await (await session.NextRequestAsync(entry.Expression, 0, DebuggerWatchEvaluationMode.Explicit)).ReplyAsync(42);
        await evaluate;
        Assert.Same(entry, Assert.Single(runspace.WatchEntries));
        Assert.Empty(runspace.PinnedWatchEntries);

        Assert.True(quickWatch.PinCommand.CanExecute(null));
        quickWatch.PinCommand.Execute(null);
        await old.ReplyAsync(99);
        await olderRefresh;
        Assert.Same(entry, Assert.Single(runspace.WatchEntries));
        Assert.Same(entry, Assert.Single(runspace.PinnedWatchEntries));
        AssertFrameResult(entry, 42, runspace.SelectedCallStackFrame!.Summary, 0);
        Assert.Same(entry, runspace.EditingWatchEntry);
        Assert.Equal("$draft", runspace.WatchExpressionInput);
        Assert.Null(vm.QuickWatch);
        Assert.False(session.HasUnreadRequests);
    }

    [AvaloniaFact]
    public async Task ReturningToSameFrameDoesNotRevalidateAnOldBatch()
    {
        var session = new ControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        var first = AddWatch(runspace, "$first");
        var second = AddWatch(runspace, "$second");
        await StartExecutionAsync(viewModel);

        session.StopAt(10);
        var initial = await session.NextRequestAsync("$first", frameIndex: 0);
        var activeFrame = runspace.SelectedCallStackFrame!;
        string? notifiedSource = null;
        first.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(first.SourceText))
            {
                notifiedSource = first.SourceText;
            }
        };
        runspace.SelectedCallStackFrame = runspace.CallStackFrames[1];
        var otherFrame = await session.NextRequestAsync("$first", frameIndex: 1);
        Assert.Equal(runspace.SelectedCallStackFrame.Summary, first.FrameDisplay);
        Assert.Equal(first.SourceText, notifiedSource);
        runspace.SelectedCallStackFrame = activeFrame;
        var latest = await session.NextRequestAsync("$first", frameIndex: 0);
        await latest.ReplyAsync(10);
        await (await session.NextRequestAsync("$second", frameIndex: 0)).ReplyAsync(20);
        await otherFrame.ReplyAsync(99);
        await initial.ReplyAsync(98);
        await UiTestHost.WaitForAsync(() => second.EvaluationState == DebuggerWatchEvaluationState.Ready);

        Assert.False(session.HasUnreadRequests);
        AssertFrameResult(first, 10, activeFrame.Summary, 0);
        AssertFrameResult(second, 20, activeFrame.Summary, 0);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewStopInvalidatesPriorStopEvenWhenFrameIndexIsUnchanged(bool hasFrames)
    {
        var session = new ControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        var entry = AddWatch(runspace, "$watch");
        await StartExecutionAsync(viewModel);

        session.StopAt(10, hasFrames);
        var old = await session.NextRequestAsync("$watch", frameIndex: 0);
        session.StopAt(20, hasFrames);
        var current = await session.NextRequestAsync("$watch", frameIndex: 0);
        var label = runspace.SelectedCallStackFrame?.Summary ?? "Frame 0";
        await current.ReplyAsync(20);
        await old.ReplyAsync(10);
        await UiTestHost.WaitForAsync(() => entry.EvaluationState == DebuggerWatchEvaluationState.Ready);

        Assert.False(session.HasUnreadRequests);
        AssertFrameResult(entry, 20, label, 0);
    }

    [AvaloniaFact]
    public async Task BackgroundBatchDoesNotOverwriteAnEditOrEvaluateRemovedRows()
    {
        var session = new ControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        var first = AddWatch(runspace, "$first");
        var edited = AddWatch(runspace, "$original");
        var removed = AddWatch(runspace, "$removed");
        await StartExecutionAsync(viewModel);

        session.StopAt(10);
        var background = await session.NextRequestAsync("$first", frameIndex: 0);
        viewModel.RemoveWatchEntryCommand.Execute(removed);
        viewModel.EditWatchEntryCommand.Execute(edited);
        runspace.WatchExpressionInput = "$replacement";
        var edit = viewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        await (await session.NextRequestAsync("$replacement", 0, DebuggerWatchEvaluationMode.Explicit)).ReplyAsync(20);
        await edit;

        viewModel.EditWatchEntryCommand.Execute(edited);
        runspace.WatchExpressionInput = "$unsubmitted";
        await background.ReplyAsync(10);

        Assert.False(session.HasUnreadRequests);
        Assert.Equal(new[] { first, edited }, runspace.WatchEntries);
        Assert.Equal("$replacement", edited.Expression);
        AssertFrameResult(edited, 20, runspace.SelectedCallStackFrame!.Summary, 0);
        Assert.Same(edited, runspace.SelectedWatchEntry);
        Assert.Same(edited, runspace.EditingWatchEntry);
        Assert.Equal("$unsubmitted", runspace.WatchExpressionInput);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisablingRetiresWaitingAndAlreadyClaimedWatchRequests(bool reenableBeforeReply)
    {
        var session = new WatchControlledSession();
        await using var vm = await InitializeAsync(session);
        var runspace = vm.SelectedRunspace!;
        var active = AddWatch(runspace, "$active");
        active.EvaluationState = DebuggerWatchEvaluationState.Ready;
        active.EvaluationSource = DebuggerWatchEvaluationSource.LiveRunspace;
        active.DisplayValue = "17";
        active.RememberCapture();
        var queued = AddWatch(runspace, "$queued");
        await StartExecutionAsync(vm);
        session.StopAt(10, stopId: 101);
        var old = await session.NextRequestAsync(active.Expression, 0);

        vm.SetWatchEnabled(runspace, active, enabled: false);
        vm.SetWatchEnabled(runspace, queued, enabled: false);
        Assert.True(old.CancellationToken.IsCancellationRequested);
        Assert.False(vm.RefreshWatchEntryCommand.CanExecute(active));
        if (reenableBeforeReply)
        {
            vm.SetWatchEnabled(runspace, active, enabled: true);
            vm.SetWatchEnabled(runspace, queued, enabled: true);
            Assert.True(vm.RefreshWatchEntryCommand.CanExecute(active));
        }

        // The fake can still return after cancellation, like an expression already inside the engine.
        await old.ReplyAsync(99);
        Assert.False(session.HasUnreadRequests);
        Assert.Equal("17", active.DisplayValue);
        Assert.True(active.IsStale);
        Assert.Empty(active.ActiveWatchEvaluations);
        Assert.Null(queued.RawValue);
        Assert.Equal(reenableBeforeReply ? "Deferred" : "Disabled", active.StateText);
    }

    [AvaloniaFact]
    public async Task ExplicitEditAndRemovalInvalidateInFlightReplies()
    {
        var session = new ControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        await StartExecutionAsync(viewModel);
        session.StopAt(10);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped);
        var entry = AddWatch(runspace, "$original");

        var refresh = viewModel.RefreshWatchEntryCommand.ExecuteAsync(entry);
        var old = await session.NextRequestAsync("$original", 0, DebuggerWatchEvaluationMode.Explicit);
        viewModel.EditWatchEntryCommand.Execute(entry);
        runspace.WatchExpressionInput = "$replacement";
        var edit = viewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        await (await session.NextRequestAsync("$replacement", 0, DebuggerWatchEvaluationMode.Explicit)).ReplyAsync(20);
        await edit;
        await old.ReplyAsync(10);
        await refresh;

        Assert.Equal("$replacement", entry.Expression);
        AssertFrameResult(entry, 20, runspace.SelectedCallStackFrame!.Summary, 0);
        Assert.Equal("Watch evaluated in frame: $replacement", runspace.StatusText);

        var removedRefresh = viewModel.RefreshWatchEntryCommand.ExecuteAsync(entry);
        var removed = await session.NextRequestAsync("$replacement", 0, DebuggerWatchEvaluationMode.Explicit);
        viewModel.RemoveWatchEntryCommand.Execute(entry);
        var replacement = AddWatch(runspace, "$replacement");
        await removed.ReplyAsync(30);
        await removedRefresh;

        Assert.Same(replacement, Assert.Single(runspace.WatchEntries));
        Assert.Null(runspace.SelectedWatchEntry);
        Assert.Equal(DebuggerWatchEvaluationState.Deferred, replacement.EvaluationState);
        Assert.Equal("Removed watch: $replacement", runspace.StatusText);
    }

    [AvaloniaFact]
    public async Task WatchRequestsCarryTheCapturedStopForBothModesAndIgnoreLateReplies()
    {
        var session = new WatchControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        var entry = AddWatch(runspace, "$probe");
        await StartExecutionAsync(viewModel);

        session.StopAt(10, stopId: 17);
        var passive = await session.NextRequestAsync(entry.Expression, 0);
        Assert.Equal(17L, passive.StopId);
        var refresh = viewModel.RefreshWatchEntryCommand.ExecuteAsync(entry);
        var explicitRequest = await session.NextRequestAsync(entry.Expression, 0, DebuggerWatchEvaluationMode.Explicit);
        Assert.Equal(17L, explicitRequest.StopId);

        session.StopAt(20, stopId: 18);
        var current = await session.NextRequestAsync(entry.Expression, 0);
        Assert.Equal(18L, current.StopId);
        await passive.ReplyAsync(10);
        await explicitRequest.ReplyAsync(11);
        await refresh;
        Assert.Equal(DebuggerWatchEvaluationState.Evaluating, entry.EvaluationState);
        Assert.Null(entry.RawValue);
        await current.ReplyAsync(20);
        await UiTestHost.WaitForAsync(() => entry.EvaluationState == DebuggerWatchEvaluationState.Ready);
        AssertFrameResult(entry, 20, runspace.SelectedCallStackFrame!.Summary, 0);

        var rejectedRefresh = viewModel.RefreshWatchEntryCommand.ExecuteAsync(entry);
        var rejected = await session.NextRequestAsync(entry.Expression, 0, DebuggerWatchEvaluationMode.Explicit);
        Assert.Equal(18L, rejected.StopId);
        await rejected.RejectAsync();
        await rejectedRefresh;
        Assert.Equal(DebuggerWatchEvaluationState.Deferred, entry.EvaluationState);
        Assert.Null(entry.RawValue);
    }

    [AvaloniaFact]
    public async Task QuickWatchUsesItsOpeningStopAndDoesNotPublishARejectedEvaluation()
    {
        var session = new WatchControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        await StartExecutionAsync(viewModel);

        session.StopAt(10, stopId: 17);
        await UiTestHost.WaitForAsync(() => viewModel.CanOpenQuickWatch);
        var first = Assert.IsType<QuickWatchViewModel>(viewModel.OpenQuickWatch("$probe"));
        var evaluate = first.EvaluateCommand.ExecuteAsync(null);
        var rejected = await session.NextRequestAsync("$probe", 0, DebuggerWatchEvaluationMode.Explicit);
        Assert.Equal(17L, rejected.StopId);
        await rejected.RejectAsync();
        await evaluate;
        Assert.Null(first.Result);
        Assert.False(first.PinCommand.CanExecute(null));

        session.StopAt(20, stopId: 18);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.StopId == 18);
        Assert.Null(viewModel.QuickWatch);
        Assert.False(first.EvaluateCommand.CanExecute(null));
        var second = Assert.IsType<QuickWatchViewModel>(viewModel.OpenQuickWatch("$probe"));
        evaluate = second.EvaluateCommand.ExecuteAsync(null);
        var accepted = await session.NextRequestAsync("$probe", 0, DebuggerWatchEvaluationMode.Explicit);
        Assert.Equal(18L, accepted.StopId);
        await accepted.ReplyAsync(42);
        await evaluate;
        Assert.Equal(42, second.Result?.RawValue);
        Assert.True(second.PinCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task ResumeRequestRejectsFrameReplyBeforeResumedEvent()
    {
        var session = new ControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        var settled = AddWatch(runspace, "$settled");
        var pending = AddWatch(runspace, "$pending");
        await StartExecutionAsync(viewModel);

        session.StopAt(10);
        await (await session.NextRequestAsync("$settled", frameIndex: 0)).ReplyAsync(10);
        var old = await session.NextRequestAsync("$pending", frameIndex: 0);
        var label = runspace.SelectedCallStackFrame!.Summary;
        await viewModel.ContinueDebugCommand.ExecuteAsync(null);
        Assert.True(runspace.IsDebuggerStopped);
        await old.ReplyAsync(20);
        Assert.Null(pending.RawValue);
        Assert.Equal(DebuggerWatchEvaluationState.Deferred, pending.EvaluationState);

        session.Publish(new DebuggerResumedEvent(DebugResumeActionKind.Continue, DateTimeOffset.UtcNow));
        await UiTestHost.WaitForAsync(() => !runspace.IsDebuggerStopped);
        Assert.True(settled.IsStale);
        AssertFrameResult(settled, 10, label, 0);
    }

    [AvaloniaFact]
    public async Task RejectedResumeDoesNotClearTheNextStopsPendingRequest()
    {
        var rejectFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rejectSecond = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new ResumeControlledSession((_, stopId) => stopId == 17 ? rejectFirst.Task : rejectSecond.Task);
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        await StartExecutionAsync(viewModel);

        session.StopAt(10, stopId: 17);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.StopId == 17);
        var first = viewModel.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsWatchResumePending);

        session.StopAt(20, stopId: 18);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.StopId == 18);
        var second = viewModel.StepOverCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsWatchResumePending);

        rejectFirst.SetResult(false);
        await first;
        Assert.Equal(18, runspace.CurrentDebuggerStop!.StopId);
        Assert.True(runspace.IsWatchResumePending);

        runspace.CurrentDebuggerStop = runspace.CurrentDebuggerStop with { InvocationName = "Refreshed" };
        rejectSecond.SetResult(false);
        await second;
        Assert.False(runspace.IsWatchResumePending);
        Assert.True(runspace.IsDebuggerStopped);
    }

    [AvaloniaFact]
    public async Task PausedStopDoesNotFallThroughToPipelineCancellation()
    {
        var requests = new List<(DebugResumeActionKind Action, long StopId)>();
        var session = new ResumeControlledSession((action, id) =>
        {
            requests.Add((action, id));
            return Task.FromResult(false);
        });
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        await StartExecutionAsync(viewModel);
        session.StopAt(10, stopId: 42);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.StopId == 42);

        await viewModel.StopCommand.ExecuteAsync(null);
        Assert.Equal((DebugResumeActionKind.Stop, 42L), Assert.Single(requests));
        Assert.True(runspace.IsDebuggerStopped);
        Assert.False(runspace.IsWatchResumePending);
    }

    [AvaloniaFact]
    public async Task RejectedConsolePreservesDraftAndAcceptedEventsOwnTheTranscript()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new ConsoleControlledSession(_ => pending.Task);
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        await StartExecutionAsync(viewModel);
        session.StopAt(10, stopId: 17);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.StopId == 17);
        const string discarded = "throw 'not accepted'";
        runspace.CommandText = discarded;
        var submitting = viewModel.RunCommandCommand.ExecuteAsync(null);
        var unwanted = Assert.Single(session.Submissions);
        Assert.Equal((discarded, 0, 17L), (unwanted.CommandText, unwanted.FrameIndex, unwanted.StopId));
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.CommandText == discarded);
        session.StopAt(20, stopId: 18);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.StopId == 18);
        var status = runspace.StatusText;
        pending.SetResult(false);
        await submitting;
        Assert.Equal(discarded, runspace.CommandText);
        Assert.Equal(status, runspace.StatusText);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.CommandText == discarded);
        runspace.TryMoveHistory(-1);
        Assert.NotEqual(discarded, runspace.CommandText);

        const string accepted = "'accepted'";
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Submit = _ => completion.Task;
        runspace.CommandText = accepted;
        var valid = viewModel.RunCommandCommand.ExecuteAsync(null);
        var current = session.Submissions[^1];
        Assert.Equal((accepted, 0, 18L), (current.CommandText, current.FrameIndex, current.StopId));
        runspace.CommandText = "newer draft";
        runspace.CommandText = accepted;
        completion.SetResult(true);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.False(valid.IsCompleted);
        session.Publish(new DebuggerCommandStartedEvent(current, DateTimeOffset.UtcNow));
        session.Publish(new ConsoleTextReceivedEvent("console line", DateTimeOffset.UtcNow));
        session.Publish(new DebuggerCommandCompletedEvent(DateTimeOffset.UtcNow)
        {
            SubmissionId = current.SubmissionId,
            StopId = 18,
            Summary = new ExecutionSummary(accepted, false, ["console line"], [])
        });
        await valid;
        await UiTestHost.WaitForAsync(() => runspace.StatusText == $"Debugger command completed: {accepted}");
        var block = Assert.Single(runspace.TranscriptBlocks, item => item.CommandText == accepted);
        Assert.Contains("console line", block.OutputTranscriptText, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(block.CompletionPromptText));
        Assert.Equal(accepted, runspace.CommandText);
        Assert.Null(runspace.PendingDebuggerCommand);
    }

    [AvaloniaTheory]
    [InlineData(17, 17, true)]
    [InlineData(17, 18, false)]
    [InlineData(0, 0, false)]
    public async Task ResumeMatchesStopIdentityAfterSnapshotReplacement(long originalId, long replacementId, bool matches)
    {
        var requests = new List<(DebugResumeActionKind, long)>();
        var session = new ResumeControlledSession((action, id) =>
        {
            requests.Add((action, id));
            return Task.FromResult(false);
        });
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        await StartExecutionAsync(viewModel);

        session.StopAt(10, stopId: originalId);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped);
        var original = runspace.CurrentDebuggerStop!;
        var resume = viewModel.StepOverCommand.ExecuteAsync(null);
        Assert.False(runspace.IsWatchResumePending);
        runspace.CurrentDebuggerStop = original with { StopId = replacementId };
        await resume;

        if (matches)
        {
            Assert.Equal((DebugResumeActionKind.StepOver, originalId), Assert.Single(requests));
        }
        else
        {
            Assert.Empty(requests);
        }
        Assert.False(runspace.IsWatchResumePending);
    }

    [AvaloniaFact]
    public async Task LiveReplyCannotOverwriteNewerSameExpressionRequestsOrDeferredEdits()
    {
        var session = new ControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        var entry = AddWatch(runspace, "$original");

        var evaluate = viewModel.RefreshWatchEntryCommand.ExecuteAsync(entry);
        var old = await session.NextRequestAsync("$original", frameIndex: -1);
        runspace.WatchExpressionInput = entry.Expression;
        var evaluateNow = viewModel.EvaluateWatchNowCommand.ExecuteAsync(null);
        await (await session.NextRequestAsync("$original", frameIndex: -1)).ReplyAsync(20);
        await evaluateNow;
        await old.ReplyAsync(10);
        await evaluate;

        Assert.Equal(20, entry.RawValue);
        Assert.Equal("Live runspace", entry.LastUpdatedFrame);
        Assert.Equal(-1, entry.LastUpdatedFrameIndex);

        var reEvaluate = viewModel.EvaluateWatchNowCommand.ExecuteAsync(null);
        var pending = await session.NextRequestAsync("$original", frameIndex: -1);
        viewModel.EditWatchEntryCommand.Execute(entry);
        runspace.WatchExpressionInput = "$replacement";
        await viewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        await pending.ReplyAsync(30);
        await reEvaluate;

        Assert.Equal("$replacement", entry.Expression);
        Assert.Equal(DebuggerWatchEvaluationState.Deferred, entry.EvaluationState);
        Assert.Null(entry.RawValue);
        Assert.Equal("Watch added and deferred: $replacement", runspace.StatusText);
    }

    [AvaloniaFact]
    public async Task StopInvalidatesLiveReplyEvenIfTheSameRowReturnsWithoutAnotherRequest()
    {
        var session = new ControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        var entry = AddWatch(runspace, "$watch");
        await StartExecutionAsync(viewModel);

        var evaluate = viewModel.RefreshWatchEntryCommand.ExecuteAsync(entry);
        var live = await session.NextRequestAsync("$watch", frameIndex: -1);
        var version = entry.WatchRequestVersion;
        // Keep the row out of the stopped refresh batch, then restore its identity without claiming another request.
        runspace.WatchEntries.Remove(entry);
        session.StopAt(10);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped);
        runspace.WatchEntries.Add(entry);
        var stopStatus = runspace.StatusText;
        await live.ReplyAsync(10);
        await evaluate;

        Assert.False(session.HasUnreadRequests);
        Assert.Null(entry.RawValue);
        Assert.Equal(version, entry.WatchRequestVersion);
        Assert.NotEqual(DebuggerWatchEvaluationState.Ready, entry.EvaluationState);
        Assert.Equal(stopStatus, runspace.StatusText);
    }

    [AvaloniaFact]
    public async Task PinnedManualWatchKeepsItsCapturedFrameUntilAnExplicitRefresh()
    {
        var session = new ControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        var entry = AddWatch(runspace, "Invoke-PinnedWork");
        await StartExecutionAsync(viewModel);
        session.StopAt(10);
        await (await session.NextRequestAsync(entry.Expression, 0)).ReplyManualOnlyAsync();

        var refresh = viewModel.RefreshWatchEntryCommand.ExecuteAsync(entry);
        await (await session.NextRequestAsync(entry.Expression, 0, DebuggerWatchEvaluationMode.Explicit)).ReplyAsync(42);
        await refresh;
        var oldFrame = runspace.SelectedCallStackFrame!.Summary;
        viewModel.TogglePinWatchEntryCommand.Execute(entry);
        Assert.Same(entry, Assert.Single(runspace.PinnedWatchEntries));

        runspace.SelectedCallStackFrame = runspace.CallStackFrames[1];
        var automatic = await session.NextRequestAsync(entry.Expression, 1);
        Assert.Equal("42", entry.DisplayValue);
        Assert.Equal(oldFrame, entry.LastUpdatedFrame);
        Assert.True(entry.IsStale);
        await automatic.ReplyManualOnlyAsync();
        await UiTestHost.WaitForAsync(() => entry.EvaluationState == DebuggerWatchEvaluationState.ManualOnly);
        Assert.Equal("42", entry.DisplayValue);
        Assert.Equal($"Last frame value • {oldFrame}", entry.SourceText);
        Assert.Null(entry.RawValue);
        Assert.Equal(0, entry.LastUpdatedFrameIndex);

        var next = viewModel.RefreshWatchEntryCommand.ExecuteAsync(entry);
        await (await session.NextRequestAsync(entry.Expression, 1, DebuggerWatchEvaluationMode.Explicit)).ReplyAsync(43);
        await next;
        AssertFrameResult(entry, 43, runspace.SelectedCallStackFrame.Summary, 1);
        Assert.False(entry.IsStale);
        Assert.False(session.HasUnreadRequests);
    }

    [AvaloniaFact]
    public async Task ExplicitRefreshWinsOverAutomaticPolicyReplyAndFrameChangesReapplyPolicy()
    {
        var session = new ControlledSession();
        await using var viewModel = await InitializeAsync(session);
        var runspace = viewModel.SelectedRunspace!;
        var entry = AddWatch(runspace, "Invoke-Work");
        await StartExecutionAsync(viewModel);

        session.StopAt(10);
        var automatic = await session.NextRequestAsync(entry.Expression, 0);
        var refreshAll = viewModel.RefreshDebuggerStateCommand.ExecuteAsync(null);
        await (await session.NextRequestAsync(entry.Expression, 0, DebuggerWatchEvaluationMode.Explicit)).ReplyAsync(42);
        await refreshAll;
        await automatic.ReplyManualOnlyAsync();
        AssertFrameResult(entry, 42, runspace.SelectedCallStackFrame!.Summary, 0);

        runspace.SelectedCallStackFrame = runspace.CallStackFrames[1];
        await (await session.NextRequestAsync(entry.Expression, 1)).ReplyManualOnlyAsync();
        await UiTestHost.WaitForAsync(() => entry.EvaluationState == DebuggerWatchEvaluationState.ManualOnly);
        Assert.Equal("Manual only", entry.StateText);
        Assert.Contains("Refresh", entry.DisplayValue, StringComparison.Ordinal);
        Assert.Null(entry.RawValue);
        Assert.Equal(-1, entry.LastUpdatedFrameIndex);
        Assert.False(entry.IsError);

        var refreshRow = viewModel.RefreshWatchEntryCommand.ExecuteAsync(entry);
        await (await session.NextRequestAsync(entry.Expression, 1, DebuggerWatchEvaluationMode.Explicit)).ReplyAsync(43);
        await refreshRow;
        AssertFrameResult(entry, 43, runspace.SelectedCallStackFrame.Summary, 1);
        Assert.False(session.HasUnreadRequests);
    }

    private static async Task<MainWindowViewModel> InitializeAsync(ControlledSession session)
    {
        var contentRoot = TestPaths.FindRepoRoot();
        using var services = new ServiceCollection()
            .AddPowerShellAnalyzerApplication()
            .AddPowerShellAnalyzerInfrastructure(contentRoot)
            .AddPowerShellAnalyzerPowerShell()
            .BuildServiceProvider();
        var viewModel = ActivatorUtilities.CreateInstance<MainWindowViewModel>(services, session, contentRoot);
        await viewModel.InitializeAsync();
        return viewModel;
    }

    private static Task StartExecutionAsync(MainWindowViewModel viewModel)
    {
        viewModel.SelectedRunspace!.CommandText = "debug script";
        return viewModel.RunCommandCommand.ExecuteAsync(null);
    }

    private static DebuggerWatchEntryViewModel AddWatch(RunspaceTabViewModel runspace, string expression)
    {
        var entry = new DebuggerWatchEntryViewModel(expression);
        runspace.WatchEntries.Add(entry);
        return entry;
    }

    private static void AssertFrameResult(DebuggerWatchEntryViewModel entry, int value, string label, int index)
    {
        Assert.Equal(DebuggerWatchEvaluationState.Ready, entry.EvaluationState);
        Assert.Equal(DebuggerWatchEvaluationSource.DebuggerFrame, entry.EvaluationSource);
        Assert.Equal(value, entry.RawValue);
        Assert.Equal(label, entry.FrameDisplay);
        Assert.Equal(label, entry.LastUpdatedFrame);
        Assert.Equal(index, entry.LastUpdatedFrameIndex);
    }

    private sealed class PendingRequest(
        string expression, int frameIndex, DebuggerWatchEvaluationMode? mode, long? stopId, CancellationToken cancellationToken)
    {
        private readonly TaskCompletionSource<DebuggerWatchResult?> _reply = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Expression { get; } = expression;
        public int FrameIndex { get; } = frameIndex;
        public DebuggerWatchEvaluationMode? Mode { get; } = mode;
        public long? StopId { get; } = stopId;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public Task<DebuggerWatchResult?> Reply => _reply.Task;

        public Task ReplyAsync(int value) => ReplyAsync(new DebuggerWatchResult([value], [], value.ToString()));

        public Task ReplyManualOnlyAsync() => ReplyAsync(new DebuggerWatchResult([], [], RequiresExplicitEvaluation: true));

        public Task RejectAsync() => ReplyAsync(null);

        private async Task ReplyAsync(DebuggerWatchResult? result)
        {
            Dispatcher.UIThread.VerifyAccess();
            _reply.SetResult(result);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }

    private sealed class WatchControlledSession : ControlledSession, IPowerShellSession
    {
        public Task<DebuggerWatchResult?> TryEvaluatePausedWatchAsync(
            long expectedStopId, string expression, int frameIndex, DebuggerWatchEvaluationMode mode,
            CancellationToken cancellationToken = default) =>
            QueueEvaluation(expression, frameIndex, mode, expectedStopId, cancellationToken);
    }

    private sealed class ResumeControlledSession(Func<DebugResumeActionKind, long, Task<bool>> resume)
        : ControlledSession, IPowerShellSession
    {
        public Task<bool> TryResumeDebuggerAsync(
            DebugResumeActionKind action, long expectedStopId, CancellationToken cancellationToken = default) =>
            resume(action, expectedStopId);
    }

    private sealed class ConsoleControlledSession(Func<DebuggerConsoleRequest, Task<bool>> submit)
        : ControlledSession, IPowerShellSession
    {
        public Func<DebuggerConsoleRequest, Task<bool>> Submit { get; set; } = submit;
        public List<DebuggerConsoleRequest> Submissions { get; } = [];

        public Task<bool> TryExecuteDebuggerCommandAsync(DebuggerConsoleRequest request,
            CancellationToken cancellationToken = default)
        {
            Submissions.Add(request);
            return Submit(request);
        }
    }

    private class ControlledSession : IPowerShellSession, IPowerShellSessionManager
    {
        private readonly Channel<SessionEvent> _events = Channel.CreateUnbounded<SessionEvent>();
        private readonly Channel<PendingRequest> _requests = Channel.CreateUnbounded<PendingRequest>();

        public string Name => "controlled";
        public bool HasUnreadRequests => _requests.Reader.TryPeek(out _);

        public async Task<PendingRequest> NextRequestAsync(
            string expression, int frameIndex, DebuggerWatchEvaluationMode mode = DebuggerWatchEvaluationMode.Automatic)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var request = await _requests.Reader.ReadAsync(timeout.Token);
            Assert.Equal(expression, request.Expression);
            Assert.Equal(frameIndex, request.FrameIndex);
            Assert.Equal(frameIndex < 0 ? null : (DebuggerWatchEvaluationMode?)mode, request.Mode);
            return request;
        }

        public void Publish(SessionEvent sessionEvent) => Assert.True(_events.Writer.TryWrite(sessionEvent));

        public void StopAt(int line, bool hasFrames = true, long stopId = 0)
        {
            DebugCallStackFrameInfo Frame(int index) =>
                new(index, $"Frame{index}", "test.ps1", line + index, 1, string.Empty, []);

            Publish(new DebuggerStoppedEvent(
                new DebugStopInfo("test.ps1", line, 1, "Frame0", "Test", 0, [], hasFrames ? [Frame(0), Frame(1)] : [], [])
                {
                    StopId = stopId
                },
                DateTimeOffset.UtcNow));
        }

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromResult<IPowerShellSession>(this);

        public Task<ChannelReader<SessionEvent>> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(_events.Reader);

        public Task<ExecutionSummary> ExecuteDebuggerCommandAsync(string commandText, int frameIndex = 0, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Watch evaluation must not execute a Debug Console command.");

        public async Task<DebuggerWatchResult> EvaluatePausedWatchAsync(
            string expression, int frameIndex, DebuggerWatchEvaluationMode mode, CancellationToken cancellationToken = default) =>
            await QueueEvaluation(expression, frameIndex, mode) ?? throw new InvalidOperationException("Legacy watch yielded no evaluation.");

        public async Task<ExecutionSummary> ExecuteWatchExpressionAsync(string expression, CancellationToken cancellationToken = default)
        {
            var reply = await QueueEvaluation(expression, frameIndex: -1, mode: null)
                ?? throw new InvalidOperationException("Live watch yielded no evaluation.");
            return new ExecutionSummary(expression, WasStopped: false, reply.OutputObjects, reply.Errors);
        }

        protected Task<DebuggerWatchResult?> QueueEvaluation(
            string expression, int frameIndex, DebuggerWatchEvaluationMode? mode, long? stopId = null,
            CancellationToken cancellationToken = default)
        {
            var request = new PendingRequest(expression, frameIndex, mode, stopId, cancellationToken);
            Assert.True(_requests.Writer.TryWrite(request));
            return request.Reply;
        }

        public IReadOnlyList<BreakpointInfo> GetBreakpointSnapshot() => [];
        public Task<IReadOnlyList<ProviderEntry>> GetDrivesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]);
        public Task<string> GetPromptTextAsync(CancellationToken cancellationToken = default) => Task.FromResult("PS> ");
        public Task StopAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ResumeDebuggerAsync(DebugResumeActionKind action, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<ParseIssue>> ParseAsync(string scriptText, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CompletionItem>> CompleteAsync(string scriptText, int cursorIndex, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CompletionItem>>([]);
        public Task<AliasExpansion?> GetAliasExpansionAsync(string scriptText, int caretOffset, CancellationToken cancellationToken = default) => Task.FromResult<AliasExpansion?>(null);
        public Task<IReadOnlyList<CompletionItem>> CompletePausedDebuggerAsync(DebugStopInfo stop, string scriptText, int cursorIndex, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CompletionItem>>([]);
        public Task<HelpContent> GetHelpAsync(string commandName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProviderEntry>> GetChildrenAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BreakpointInfo?> ToggleLineBreakpointAsync(string sourcePath, int line, int column = 0, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BreakpointInfo> AddLineBreakpointAsync(string sourcePath, int line, CancellationToken cancellationToken = default,
            bool deferBinding = false) => throw new NotSupportedException();
        public Task<bool> SetBreakpointEnabledAsync(int breakpointId, bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> SetLineBreakpointConditionAsync(int breakpointId, string? condition, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> RemoveBreakpointAsync(int breakpointId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ObjectInspectionSnapshot?> InspectObjectAsync(object target, bool previewOnly, DebugStopInfo? debuggerStop, int debuggerFrame,
            CancellationToken cancellationToken = default, bool evaluateDeferred = false) =>
            Task.FromResult<ObjectInspectionSnapshot?>(new PowerShellAnalyzer.Application.Services.ObjectInspectionService().Inspect(target));
        public Task SetInspectablePropertyAsync(object target, string propertyName, object? value,
            CancellationToken cancellationToken = default, DebugStopInfo? debuggerStop = null, int debuggerFrame = 0) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            _events.Writer.TryComplete();
            _requests.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
