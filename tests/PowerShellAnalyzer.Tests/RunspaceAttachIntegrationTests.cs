using System.Reflection;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RunspaceAttachIntegrationTests
{
    [Fact]
    public async Task RestartAdmissionCannotStopAnAttachedChildFromASavedController()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("restart-attach-controller");
        var directory = Directory.CreateTempSubdirectory("psa-restart-attach-");
        try
        {
            var path = Path.Combine(directory.FullName, "controller.ps1");
            var source = child.AttachCommand;
            await File.WriteAllTextAsync(path, source, token);
            await child.AttachGate.WaitForEntryAsync(token);
            var launchId = Guid.NewGuid();
            var events = await controller.ExecuteAsync(new ExecutionRequest(
                $"& '{path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File, SourcePath: path,
                StartInDebugger: true, ExpectedSavedFileText: source) { DebugLaunchId = launchId }, token);
            await child.WaitForAttachAsync(token);
            child.AttachGate.Release();

            var stop = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.True(stop.IsAttachedRunspace);
            var watchId = Guid.NewGuid();
            Assert.Null(await controller.TryEvaluateInterruptibleWatchAsync(stop.StopId, "42", stop.ActiveFrameIndex, watchId, token));
            Assert.False(await controller.TryInterruptPausedWatchAsync(stop.StopId, watchId));
            Assert.False(await controller.TryStopDebugLaunchAsync(launchId, token));
            Assert.True(child.IsAttached);
            Assert.False(child.TailGate.HasEntered);
            Assert.True(await controller.TryDetachDebuggerAsync(stop, token));
            await child.TailGate.WaitForEntryAsync(token);
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
            Assert.False((await ReadUntilAsync<ExecutionCompletedEvent>(events, token)).Summary.WasStopped);
        }
        finally
        {
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnverifiedForwardedStopContinuesWithoutPublishingOrStoppingTheChild(bool controllerStopPending)
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("attach-unverified-stop");
        var controllerRunspace = controller.NativeRunspace;
        var debugger = controllerRunspace.Debugger;
        const BindingFlags privateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var handler = typeof(PowerShellSession).GetMethod("HandleDebuggerStop", privateInstance)!
            .CreateDelegate<EventHandler<DebuggerStopEventArgs>>(controller);
        var pipelineSync = typeof(PowerShellSession).GetField("_pipelineSync", privateInstance)!.GetValue(controller)!;
        var forwarded = new TaskCompletionSource<(DebuggerResumeAction Action, Task? ControllerStop)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        debugger.DebuggerStop -= handler;
        debugger.DebuggerStop += ObscureForwardedStop;
        try
        {
            var events = await StartAttachAsync(controller, child, token);
            var finished = ReadUntilAsync<ExecutionCompletedEvent>(events, token, rejectDebuggerStop: true);
            child.AttachGate.Release();

            if (await Task.WhenAny(forwarded.Task, finished).WaitAsync(token) == finished)
            {
                await finished;
            }

            var observed = await forwarded.Task.WaitAsync(token);
            Assert.Equal(DebuggerResumeAction.Continue, observed.Action);
            await child.TailGate.WaitForEntryAsync(token);
            await (observed.ControllerStop ?? controller.StopAsync(token)).WaitAsync(token);
            var completed = await finished.WaitAsync(token);
            Assert.True(completed.Summary.WasStopped);
            Assert.False(child.IsAttached);
            Assert.False(child.Invocation.IsCompleted);
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
        }
        finally
        {
            debugger.DebuggerStop -= ObscureForwardedStop;
            debugger.DebuggerStop += handler;
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }

        void ObscureForwardedStop(object? sender, DebuggerStopEventArgs args)
        {
            var original = Runspace.DefaultRunspace;
            try
            {
                Assert.NotNull(original);
                Assert.NotSame(controllerRunspace, original);
                Assert.Same(args.InvocationInfo, original.Debugger.GetDebuggerStopArgs()?.InvocationInfo);

                // The sender and controller stop snapshot are real. Disguise the ambient runspace
                // as the controller, even though this callback is on the child's execution thread.
                Runspace.DefaultRunspace = controllerRunspace;
                args.ResumeAction = DebuggerResumeAction.StepOver;
                Task? stop = null;
                if (controllerStopPending)
                {
                    // StopAsync records cancellation synchronously. Hold its worker until the
                    // already-forwarded callback has made its decision.
                    lock (pipelineSync)
                    {
                        stop = controller.StopAsync(token);
                        handler(sender, args);
                    }
                }
                else
                {
                    handler(sender, args);
                }
                forwarded.TrySetResult((args.ResumeAction, stop));
            }
            catch (Exception error)
            {
                args.ResumeAction = DebuggerResumeAction.Continue;
                forwarded.TrySetException(error);
            }
            finally
            {
                Runspace.DefaultRunspace = original;
            }
        }
    }

    [Fact]
    public async Task CancelingControllerWhilePauseIsPendingDoesNotArmTheDetachedChild()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("attach-pause-controller");
        var childStops = 0;
        child.ObserveDebuggerStops(() => Interlocked.Increment(ref childStops));
        try
        {
            await child.AttachGate.WaitForEntryAsync(token);
            var events = await controller.ExecuteAsync(new ExecutionRequest(child.CreateAttachCommand(breakAll: false)), token);
            await child.WaitForAttachAsync(token);
            Assert.True(await controller.RequestDebuggerPauseAsync(token));
            await controller.StopAsync(token).WaitAsync(token);
            var finished = await ReadUntilAsync<ExecutionCompletedEvent>(events, token, rejectDebuggerStop: true);
            Assert.True(finished.Summary.WasStopped);
            Assert.False(child.IsAttached);

            child.ReleaseGates();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
            Assert.Equal(0, Volatile.Read(ref childStops));
        }
        finally
        {
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Theory]
    [InlineData("detach")]
    [InlineData("d")]
    [InlineData("stop")]
    public async Task NativeAttachUsesTheChildFramesAndKeepsDetachDistinctFromStop(string exit)
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("attach-controller");
        try
        {
            var events = await StartAttachAsync(controller, child, token);
            child.AttachGate.Release();

            var initial = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.True(initial.IsAttachedRunspace);
            Assert.DoesNotContain(initial.CallStack, frame => frame.IsHostInfrastructure);
            Assert.Equal(child.ScriptPath, initial.ScriptPath);
            Assert.Equal(6, initial.Line);
            var activeFrame = initial.CallStack[initial.ActiveFrameIndex];
            Assert.Equal("Invoke-AttachChildProbe", activeFrame.FunctionName);
            Assert.Equal(child.ScriptPath, activeFrame.ScriptPath);
            var caller = Assert.Single(initial.CallStack, frame => frame.Index > activeFrame.Index);
            var firstValue = Assert.Single(initial.Locals, local => local.Name == "childValue");
            Assert.Equal(41, firstValue.RawValue);
            Assert.Null(firstValue.Change);
            var capturedChild = Assert.Single(initial.Locals, local => local.Name == "childSnapshot");
            Assert.Null(capturedChild.RawValue);
            Assert.False(capturedChild.CanSetValue);
            Assert.False(capturedChild.CanEditCollection);
            Assert.Null(await controller.OpenDebuggerLocalCollectionAsync(initial, activeFrame.Index, capturedChild, token));
            Assert.Equal("North", Assert.Single(capturedChild.CapturedStructure!.Members, member => member.Name == "['Station']").Value);
            Assert.All(capturedChild.CapturedStructure.Members, member => Assert.Null(member.WatchSuffix));
            var capturedCaller = Assert.Single(caller.Locals, local => local.Name == "childSnapshot");
            Assert.Equal("Control", Assert.Single(capturedCaller.CapturedStructure!.Members).Value);
            const string signatureText = "Write-Output -InputObject 1";
            Assert.Null(await controller.GetPausedCommandSignatureHelpAsync(initial, signatureText, signatureText.Length, token));
            var passiveWatch = await controller.EvaluatePausedWatchAsync("$childValue", activeFrame.Index,
                DebuggerWatchEvaluationMode.Automatic, token);
            Assert.Equal(41, Assert.Single(passiveWatch.OutputObjects));
            var missingWatch = await controller.EvaluatePausedWatchAsync("$psaAttachIsolation", activeFrame.Index,
                DebuggerWatchEvaluationMode.Automatic, token);
            Assert.True(missingWatch.RequiresExplicitEvaluation);
            Assert.Empty(missingWatch.OutputObjects);
            var explicitWatch = await controller.EvaluatePausedWatchAsync("$childValue", activeFrame.Index,
                DebuggerWatchEvaluationMode.Explicit, token);
            Assert.Contains("Debug Console", Assert.Single(explicitWatch.Errors), StringComparison.Ordinal);

            var target = new PSObject();
            target.Properties.Add(new PSNoteProperty("Count", 1));
            target.Properties.Add(new PSScriptProperty("Deferred", ScriptBlock.Create("throw 'must not evaluate from the controller'")));
            var preview = await controller.InspectObjectAsync(target, previewOnly: false, initial, activeFrame.Index, token, evaluateDeferred: true);
            Assert.NotNull(preview);
            Assert.True(preview.IsPreview);
            Assert.DoesNotContain(preview.SummaryEntries, item => item.CanReadLive);
            Assert.Null(await controller.ReadInspectorPropertyAsync(target, preview, "Deferred", initial, activeFrame.Index, token));
            var write = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetInspectablePropertyAsync(
                target, "Count", 4, token, initial, activeFrame.Index));
            Assert.Contains("read-only", write.Message, StringComparison.Ordinal);
            Assert.Equal(1, target.Properties["Count"].Value);

            var local = await controller.ExecuteDebuggerCommandAsync("$childValue", activeFrame.Index, token);
            Assert.Empty(local.Errors);
            Assert.Equal(41, Assert.Single(local.OutputObjects));
            Assert.True(local.DebugStopInfo?.IsAttachedRunspace);
            var captured = await controller.ExecuteDebuggerCommandAsync("[pscustomobject]@{ Caption = 'child-owned' }", activeFrame.Index, token);
            Assert.Empty(captured.Errors);
            Assert.Equal("<System.Management.Automation.PSCustomObject>", Assert.Single(captured.OutputObjects));
            var scalarEvent = await ReadUntilAsync<OutputReceivedEvent>(events, token);
            Assert.Equal(41, scalarEvent.Value);
            var capturedEvent = await ReadUntilAsync<OutputReceivedEvent>(events, token);
            Assert.Equal(Assert.Single(captured.OutputObjects), capturedEvent.Value);
            var callerEvaluation = await controller.ExecuteDebuggerCommandAsync("$childValue", caller.Index, token);
            Assert.Contains("Select the stopped frame", Assert.Single(callerEvaluation.Errors), StringComparison.Ordinal);
            await controller.ResumeDebuggerAsync(DebugResumeActionKind.StepOver, token);
            var stepped = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Equal(child.ScriptPath, stepped.ScriptPath);
            Assert.Equal(7, stepped.Line);
            var steppedValue = Assert.Single(stepped.Locals, local => local.Name == "childValue");
            Assert.Equal(42, steppedValue.RawValue);
            Assert.Equal(new DebugVariableChange("System.Int32", "41"), steppedValue.Change);
            await Assert.ThrowsAsync<InvalidOperationException>(() => controller.DetachDebuggerAsync(initial, token));
            Assert.False(await controller.TryDetachDebuggerAsync(initial, token));
            Assert.False(await controller.TryExecuteDebuggerCommandAsync(
                new(Guid.NewGuid(), initial.StopId, activeFrame.Index, "throw 'stale command must not run'"), token));
            Assert.False(await controller.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, initial.StopId, token));

            if (exit == "stop")
            {
                Assert.True(await controller.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stepped.StopId, token));
                await child.WaitForInvocationEndAsync(token);
                Assert.False(child.TailGate.HasEntered);
                Assert.DoesNotContain(child.Output, item => Equals(item.BaseObject, "child-tail"));
                // The attach cmdlet waits for a new script even after this script stops.
                await controller.StopAsync(token).WaitAsync(token);
                await ReadUntilAsync<ExecutionCompletedEvent>(events, token);
            }
            else
            {
                if (exit == "d")
                {
                    var detach = await controller.ExecuteDebuggerCommandAsync("  D  ", caller.Index, token);
                    Assert.Empty(detach.Errors);
                    Assert.Equal(DebugResumeActionKind.Continue, detach.DebuggerResumeAction);
                }
                else
                {
                    var refreshed = await controller.ExecuteDebuggerCommandAsync("$childValue", stepped.ActiveFrameIndex, token);
                    Assert.True(await controller.TryDetachDebuggerAsync(Assert.IsType<DebugStopInfo>(refreshed.DebugStopInfo), token));
                }

                await ReadUntilAsync<ExecutionCompletedEvent>(events, token);
                await child.TailGate.WaitForEntryAsync(token);
                Assert.False(child.IsAttached);
                Assert.False(child.Invocation.IsCompleted);
                child.TailGate.Release();
                await child.Invocation.WaitAsync(token);
                Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
            }

            Assert.False(child.IsAttached);
            Assert.Equal(RunspaceAvailability.Available, child.Availability);
        }
        finally
        {
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Fact]
    public async Task StopIdSurvivesRefreshButCannotResumeTheNextNativeStop()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("attach-stop-identity");
        IPowerShellSession session = controller;
        try
        {
            var events = await StartAttachAsync(controller, child, token);
            child.AttachGate.Release();

            var first = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.True(first.IsAttachedRunspace);
            Assert.Equal(6, first.Line);
            Assert.True(first.StopId > 0);
            var command = await session.ExecuteDebuggerCommandAsync("$childValue", first.ActiveFrameIndex, token);
            Assert.Empty(command.Errors);
            var refreshed = Assert.IsType<DebugStopInfo>(command.DebugStopInfo);
            Assert.NotSame(first, refreshed);
            Assert.Equal(first.StopId, refreshed.StopId);

            Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, refreshed.StopId, token));
            var second = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Equal(7, second.Line);
            Assert.True(second.StopId > first.StopId);

            Assert.False(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, first.StopId, token));
            Assert.False(await session.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, first.StopId, token));
            Assert.False(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, 0, token));
            Assert.False(child.TailGate.HasEntered);

            Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, second.StopId, token));
            Assert.Equal(DebugResumeActionKind.Continue, (await ReadUntilAsync<DebuggerResumedEvent>(events, token)).Action);
            await child.TailGate.WaitForEntryAsync(token);
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
        }
        finally
        {
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelingAttachBeforeAStopDoesNotCancelTheChildOrAnotherRunspace(bool raceNextStop)
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("attach-cancel-controller");
        await using var independent = new PowerShellSession("attach-independent");
        try
        {
            var events = await StartAttachAsync(controller, child, token);
            var cancel = controller.StopAsync(token);
            if (raceNextStop)
            {
                child.AttachGate.Release();
            }
            await cancel.WaitAsync(token);
            var finished = await ReadUntilAsync<ExecutionCompletedEvent>(events, token, rejectDebuggerStop: true);
            Assert.True(finished.Summary.WasStopped);
            Assert.False(child.IsAttached);
            Assert.False(child.Invocation.IsCompleted);

            child.ReleaseGates();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
            foreach (var session in new[] { controller, independent })
            {
                var next = await session.ExecuteAsync(new ExecutionRequest("'session-reusable'"), token);
                var complete = await ReadUntilAsync<ExecutionCompletedEvent>(next, token, rejectDebuggerStop: true);
                Assert.Equal("session-reusable", Assert.Single(complete.Summary.OutputObjects));
            }
        }
        finally
        {
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposingControllerWhilePausedDetachesWithoutStoppingTheChild(bool consoleCommandRunning)
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("attach-close-controller");
        try
        {
            var events = await StartAttachAsync(controller, child, token, append: "\nStart-Sleep -Seconds 30; 'controller-tail'");
            child.AttachGate.Release();
            var stop = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.True(stop.IsAttachedRunspace);
            Task<ExecutionSummary>? pending = null;
            if (consoleCommandRunning)
            {
                pending = controller.ExecuteDebuggerCommandAsync(
                    "$ConsoleGate.Signal(); Start-Sleep -Seconds 30; 'console-tail'", stop.ActiveFrameIndex, token);
                await child.ConsoleGate.WaitForEntryAsync(token);
            }

            await controller.DisposeAsync().AsTask().WaitAsync(token);
            var finished = await ReadUntilAsync<ExecutionCompletedEvent>(events, token);
            Assert.DoesNotContain(finished.Summary.OutputObjects, item => Equals(item, "controller-tail"));
            if (pending is not null)
            {
                var result = await pending.WaitAsync(token);
                Assert.DoesNotContain(result.OutputObjects, item => Equals(item, "console-tail"));
            }
            await child.TailGate.WaitForEntryAsync(token);
            Assert.False(child.IsAttached);
            Assert.False(child.Invocation.IsCompleted);
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
        }
        finally
        {
            child.ReleaseGates();
        }
    }

    [Fact]
    public async Task QueuedDetachCannotSucceedAfterStopWinsTheSameCallback()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("attach-stop-wins");
        try
        {
            var events = await StartAttachAsync(controller, child, token);
            child.AttachGate.Release();
            var stop = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            var console = controller.ExecuteDebuggerCommandAsync("$ConsoleGate.Enter()", stop.ActiveFrameIndex, token);
            await child.ConsoleGate.WaitForEntryAsync(token);
            var detach = controller.TryDetachDebuggerAsync(stop, token);
            Assert.True(await controller.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stop.StopId, token));
            child.ConsoleGate.Release();
            await console.WaitAsync(token);
            Assert.False(await detach.WaitAsync(token));
            await child.WaitForInvocationEndAsync(token);
            Assert.False(child.TailGate.HasEntered);
            await controller.StopAsync(token).WaitAsync(token);
            await ReadUntilAsync<ExecutionCompletedEvent>(events, token);
        }
        finally
        {
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Fact]
    public async Task RetiredConsoleAndLosingPausedStopCannotRunCommandsOrCancelTheController()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("attach-retired-console");
        try
        {
            var events = await StartAttachAsync(controller, child, token, append: "\n'controller-tail'");
            child.AttachGate.Release();
            var first = (await ReadUntilAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            const string inFlightText = "$ConsoleGate.Enter(); 'debug-console-value'";
            var request = new DebuggerConsoleRequest(Guid.NewGuid(), first.StopId, first.ActiveFrameIndex, inFlightText);
            var inFlight = controller.TryExecuteDebuggerCommandAsync(request, token);
            await child.ConsoleGate.WaitForEntryAsync(token);
            var started = await ReadUntilAsync<DebuggerCommandStartedEvent>(events, token);
            Assert.Equal(request, started.Request);
            Assert.False(started.CanInterrupt);
            Assert.False(await controller.TryInterruptDebuggerConsoleCommandAsync(first.StopId, request.SubmissionId));

            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
            var notStarted = controller.TryExecuteDebuggerCommandAsync(request with
            {
                SubmissionId = Guid.NewGuid(),
                CommandText = "throw 'canceled must not run'"
            }, canceled.Token);
            await canceled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => notStarted);
            var retired = controller.TryExecuteDebuggerCommandAsync(request with
            {
                SubmissionId = Guid.NewGuid(),
                CommandText = "throw 'retired must not run'"
            }, token);
            Assert.True(await controller.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, first.StopId, token));
            Assert.False(await controller.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, first.StopId, token));
            Assert.False(retired.IsCompleted);
            child.ConsoleGate.Release();
            Assert.True(await inFlight.WaitAsync(token));
            Assert.False(await retired.WaitAsync(token));

            var output = Assert.IsType<OutputReceivedEvent>(await events.ReadAsync(token));
            Assert.Equal("debug-console-value", output.Text);
            var finished = Assert.IsType<DebuggerCommandCompletedEvent>(await events.ReadAsync(token));
            Assert.Equal(request.SubmissionId, finished.SubmissionId);
            Assert.Equal(first.StopId, finished.StopId);
            Assert.Equal(inFlightText, finished.Summary?.CommandText);
            Assert.Equal(DebugResumeActionKind.StepOver, Assert.IsType<DebuggerResumedEvent>(await events.ReadAsync(token)).Action);
            var second = Assert.IsType<DebuggerStoppedEvent>(await events.ReadAsync(token)).StopInfo;
            Assert.Equal(7, second.Line);
            Assert.True(second.StopId > first.StopId);
            Assert.False(child.TailGate.HasEntered);

            Assert.True(await controller.TryDetachDebuggerAsync(second, token));
            var completed = await ReadUntilAsync<ExecutionCompletedEvent>(events, token);
            Assert.False(completed.Summary.WasStopped);
            Assert.Contains(completed.Summary.OutputObjects, value => value?.ToString() == "controller-tail");
            await child.TailGate.WaitForEntryAsync(token);
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
        }
        finally
        {
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static CancellationTokenSource CreateDeadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        return deadline;
    }

    private static async Task<ChannelReader<SessionEvent>> StartAttachAsync(PowerShellSession controller,
        AttachedRunspaceFixture child, CancellationToken token, string append = "")
    {
        await child.AttachGate.WaitForEntryAsync(token);
        var events = await controller.ExecuteAsync(new ExecutionRequest(
            "$global:psaAttachIsolation = 'controller'\n" + child.AttachCommand + append), token);
        await child.WaitForAttachAsync(token);
        return events;
    }

    private static async Task<T> ReadUntilAsync<T>(ChannelReader<SessionEvent> events, CancellationToken token,
        bool rejectDebuggerStop = false) where T : SessionEvent
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is T matched)
            {
                return matched;
            }

            if (item is ExecutionCompletedEvent completed)
            {
                throw new InvalidOperationException($"Attach ended before {typeof(T).Name}: {string.Join("; ", completed.Summary.Errors)}");
            }

            if (rejectDebuggerStop && item is DebuggerStoppedEvent)
            {
                throw new InvalidOperationException("An unexpected debugger stop was delivered after cancellation.");
            }
        }

        throw new InvalidOperationException($"Attach event stream ended before {typeof(T).Name}.");
    }
}
