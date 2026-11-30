using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedScriptDebuggerHostPromptIntegrationTests
{
    [Fact]
    public async Task MandatoryTypedPromptClosesBeforeNativeEntryAndSteppingThenReadHostWorksAfterContinue()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            param([Parameter(Mandatory)][int] $Count)
            $next = $Count + 1
            $next
            $label = Read-Host -Prompt 'Report label'
            "label:$label"
            """);
        await using var invocation = await LaunchAsync(script, token);
        var events = new InvocationEvents(invocation.Events, token);

        var mandatory = (await events.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(HostPromptKind.Structured, mandatory.Kind);
        var count = Assert.Single(mandatory.Fields);
        Assert.Equal(("Count", HostPromptFieldKind.Int32, true, false), (count.Name, count.Kind, count.IsRequired, count.HasDefault));
        Assert.False(await invocation.TryDetachAsync(null).WaitAsync(token));
        Assert.False(invocation.TryReplyToHostPrompt(mandatory.Id, new HostPromptResponse.Line("17")));
        Assert.False(invocation.TryReplyToHostPrompt(mandatory.Id, IntegerReply("not an integer")));
        Assert.True(invocation.TryReplyToHostPrompt(mandatory.Id, IntegerReply("17")));
        Assert.False(invocation.TryReplyToHostPrompt(mandatory.Id, IntegerReply("18")));
        Assert.Equal(mandatory.Id, (await events.NextAsync<HostPromptClosedEvent>()).RequestId);

        var entry = (await events.NextAsync<DebuggerStoppedEvent>()).StopInfo;
        AssertVerifiedStop(script, entry, 2);
        Assert.True(await invocation.TryResumeAsync(entry.StopId, DebugResumeActionKind.StepInto).WaitAsync(token));
        Assert.Equal(DebugResumeActionKind.StepInto, (await events.NextAsync<DebuggerResumedEvent>()).Action);
        var step = (await events.NextAsync<DebuggerStoppedEvent>()).StopInfo;
        AssertVerifiedStop(script, step, 3);
        Assert.NotEqual(entry.StopId, step.StopId);
        Assert.False(await invocation.TryResumeAsync(entry.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
        Assert.True(await invocation.TryResumeAsync(step.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
        Assert.Equal(DebugResumeActionKind.Continue, (await events.NextAsync<DebuggerResumedEvent>()).Action);

        var label = (await events.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal((HostPromptKind.Text, "Report label"), (label.Kind, label.Title));
        Assert.NotEqual(mandatory.Id, label.Id);
        Assert.Contains(events.Output, output => Equals(output.Value, 18));
        Assert.False(await invocation.TryDetachAsync(null).WaitAsync(token));
        Assert.False(await invocation.TryDetachAsync(step.StopId).WaitAsync(token));
        Assert.False(invocation.TryReplyToHostPrompt(mandatory.Id, new HostPromptResponse.Line("stale")));
        Assert.False(await invocation.TryCancelHostPromptAsync(mandatory.Id).WaitAsync(token));
        Assert.True(invocation.TryReplyToHostPrompt(label.Id, new HostPromptResponse.Line("night shift")));
        Assert.Equal(label.Id, (await events.NextAsync<HostPromptClosedEvent>()).RequestId);
        AssertSuccessfulOutput(await events.CompleteAsync(), 18, "label:night shift");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExactPromptCancellationRetiresTheRequestAndDetachLoses(bool afterContinue, bool cancelOwner)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var script = new Script(afterContinue ? """
            $value = Read-Host -Prompt 'Wait here'
            'must not run'
            """ : """
            param([Parameter(Mandatory)][int] $Count)
            'must not run'
            """);
        await using var invocation = await LaunchAsync(script, owner.Token);
        var events = new InvocationEvents(invocation.Events, token);

        if (afterContinue)
        {
            var entry = (await events.NextAsync<DebuggerStoppedEvent>()).StopInfo;
            Assert.True(await invocation.TryResumeAsync(entry.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
            Assert.Equal(DebugResumeActionKind.Continue, (await events.NextAsync<DebuggerResumedEvent>()).Action);
        }
        var pending = (await events.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(afterContinue ? HostPromptKind.Text : HostPromptKind.Structured, pending.Kind);
        HostPromptResponse reply = afterContinue ? new HostPromptResponse.Line("late") : IntegerReply("17");
        Assert.False(await invocation.TryDetachAsync(null).WaitAsync(token));
        Assert.False(invocation.TryReplyToHostPrompt(Guid.NewGuid(), reply));
        Assert.False(await invocation.TryCancelHostPromptAsync(Guid.NewGuid()).WaitAsync(token));

        if (cancelOwner)
        {
            await owner.CancelAsync().WaitAsync(token);
        }
        else
        {
            // Detach cannot win either while the prompt is pending or once exact cancellation has claimed the pipeline.
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var detach = RaceAsync(() => invocation.TryDetachAsync(null));
            var cancel = RaceAsync(() => invocation.TryCancelHostPromptAsync(pending.Id));
            start.SetResult();
            Assert.Equal(new[] { false, true }, await Task.WhenAll(detach, cancel).WaitAsync(token));

            async Task<bool> RaceAsync(Func<Task<bool>> action)
            {
                await start.Task;
                return await action();
            }
        }

        Assert.Equal(pending.Id, (await events.NextAsync<HostPromptClosedEvent>()).RequestId);
        var summary = await events.CompleteAsync();
        Assert.True(summary.WasStopped);
        Assert.Empty(summary.OutputObjects);
        Assert.False(invocation.TryReplyToHostPrompt(pending.Id, reply));
        Assert.False(await invocation.TryCancelHostPromptAsync(pending.Id).WaitAsync(token));
    }

    [Fact]
    public async Task WorkbenchAndOwnedDebuggerCannotAnswerOrCancelEachOthersPendingPrompts()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            $reply = Read-Host -Prompt 'Shared label'
            "private:$reply"
            """);
        await using IPowerShellSession workbench = new PowerShellSession("workbench");
        var workbenchEvents = new InvocationEvents(await workbench.ExecuteAsync(new ExecutionRequest("""
            $reply = Read-Host -Prompt 'Shared label'
            "workbench:$reply"
            """) { AllowHostInteraction = true }, token), token);
        var workbenchPrompt = (await workbenchEvents.NextAsync<HostPromptRequestedEvent>()).Request;
        await using var invocation = await LaunchAsync(script, token);
        var privateEvents = new InvocationEvents(invocation.Events, token);
        var entry = (await privateEvents.NextAsync<DebuggerStoppedEvent>()).StopInfo;
        Assert.True(await invocation.TryResumeAsync(entry.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
        Assert.Equal(DebugResumeActionKind.Continue, (await privateEvents.NextAsync<DebuggerResumedEvent>()).Action);
        var privatePrompt = (await privateEvents.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(workbenchPrompt.Title, privatePrompt.Title);
        Assert.NotEqual(workbenchPrompt.Id, privatePrompt.Id);

        var workbenchReply = new HostPromptResponse.Line("left");
        var privateReply = new HostPromptResponse.Line("right");
        Assert.False(invocation.TryReplyToHostPrompt(workbenchPrompt.Id, workbenchReply));
        Assert.False(workbench.TryReplyToHostPrompt(privatePrompt.Id, privateReply));
        Assert.False(await invocation.TryCancelHostPromptAsync(workbenchPrompt.Id).WaitAsync(token));
        Assert.False(await workbench.TryCancelHostPromptAsync(privatePrompt.Id).WaitAsync(token));

        Assert.True(invocation.TryReplyToHostPrompt(privatePrompt.Id, privateReply));
        Assert.Equal(privatePrompt.Id, (await privateEvents.NextAsync<HostPromptClosedEvent>()).RequestId);
        AssertSuccessfulOutput(await privateEvents.CompleteAsync(), "private:right");
        Assert.True(workbench.TryReplyToHostPrompt(workbenchPrompt.Id, workbenchReply));
        Assert.Equal(workbenchPrompt.Id, (await workbenchEvents.NextAsync<HostPromptClosedEvent>()).RequestId);
        AssertSuccessfulOutput(await workbenchEvents.CompleteAsync(), "workbench:left");
    }

    [Fact]
    public async Task DetachingAtAnExactStopPreventsNewPromptAdmissionWithoutStoppingTheScript()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var script = new Script("""
            'entry'
            try {
                $null = Read-Host -Prompt 'No longer owned' -ErrorAction Stop
                'unexpected answer'
            } catch {
                'input declined'
            }
            'continued after detach'
            """);
        await using var invocation = await LaunchAsync(script, token);
        var events = new InvocationEvents(invocation.Events, token);
        var entry = (await events.NextAsync<DebuggerStoppedEvent>()).StopInfo;
        AssertVerifiedStop(script, entry, 1);
        Assert.True(await invocation.TryDetachAsync(entry.StopId).WaitAsync(token));
        Assert.Equal(DebugResumeActionKind.Continue, (await events.NextAsync<DebuggerResumedEvent>()).Action);
        AssertSuccessfulOutput(await events.CompleteAsync(), "entry", "input declined", "continued after detach");
    }

    [Fact]
    public async Task RunningDetachAndPromptAdmissionCannotBothWin()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var gate = new DebuggerPauseTestGate();
        using var script = new Script($$"""
            {{gate.Call}}
            try {
                $reply = Read-Host -Prompt 'Race for input' -ErrorAction Stop
                "input:$reply"
            } catch {
                'input declined'
            }
            'script finished'
            """);
        await using var invocation = await LaunchAsync(script, token);
        var events = new InvocationEvents(invocation.Events, token);
        bool detached;
        try
        {
            var entry = (await events.NextAsync<DebuggerStoppedEvent>()).StopInfo;
            Assert.True(await invocation.TryResumeAsync(entry.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
            Assert.Equal(DebugResumeActionKind.Continue, (await events.NextAsync<DebuggerResumedEvent>()).Action);
            await gate.Entered.WaitAsync(token);

            var detach = invocation.TryDetachAsync(null);
            gate.Release();
            detached = await detach.WaitAsync(token);
        }
        finally
        {
            gate.Release();
        }

        if (!detached)
        {
            var prompt = (await events.NextAsync<HostPromptRequestedEvent>()).Request;
            Assert.Equal("Race for input", prompt.Title);
            Assert.True(invocation.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("accepted")));
            Assert.Equal(prompt.Id, (await events.NextAsync<HostPromptClosedEvent>()).RequestId);
        }
        AssertSuccessfulOutput(await events.CompleteAsync(), detached ? "input declined" : "input:accepted", "script finished");
    }

    private static Task<IOwnedScriptDebugInvocation> LaunchAsync(Script script, CancellationToken token) =>
        new OwnedScriptDebugLauncher(new ObjectInspectionService()).LaunchAsync(script.Path, script.Text, [], token);

    private static HostPromptResponse.Fields IntegerReply(string value) => new([new HostPromptFieldValue.Text(value)]);

    private static void AssertVerifiedStop(Script script, DebugStopInfo stop, int line)
    {
        Assert.True(stop.StopId > 0);
        Assert.False(stop.IsAttachedRunspace);
        Assert.False(stop.WasOwnedScriptBreakpoint);
        Assert.Equal((script.Path, line, 1), (stop.ScriptPath, stop.Line, stop.Column));
        var active = Assert.Single(stop.CallStack, frame => frame.Index == stop.ActiveFrameIndex);
        Assert.False(active.IsHostInfrastructure);
        Assert.Equal(script.Text, active.DataTips?.SourceText);
    }

    private static void AssertSuccessfulOutput(ExecutionSummary summary, params object[] output)
    {
        Assert.False(summary.WasStopped);
        Assert.Null(summary.DebugSourceError);
        Assert.Empty(summary.Errors);
        Assert.Equal(output, summary.OutputObjects);
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }

    private sealed class InvocationEvents(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        private readonly List<string> _errors = [];
        public List<OutputReceivedEvent> Output { get; } = [];

        public async Task<T> NextAsync<T>() where T : SessionEvent
        {
            await foreach (var item in reader.ReadAllAsync(token))
            {
                if (item is T expected) return expected;
                if (item is ErrorReceivedEvent error) _errors.Add(error.Text);
                if (item is OutputReceivedEvent output) Output.Add(output);
                if (item is HostPromptRequestedEvent or HostPromptClosedEvent or DebuggerStoppedEvent
                    or DebuggerResumedEvent or ExecutionCompletedEvent)
                {
                    var errors = item is ExecutionCompletedEvent done ? done.Summary.Errors : _errors;
                    throw new InvalidOperationException($"Expected {typeof(T).Name}, received {item.GetType().Name}. "
                        + string.Join("; ", errors));
                }
            }
            throw new InvalidOperationException($"Event stream ended before {typeof(T).Name}. " + string.Join("; ", _errors));
        }

        public async Task<ExecutionSummary> CompleteAsync()
        {
            var summary = (await NextAsync<ExecutionCompletedEvent>()).Summary;
            Assert.False(await reader.WaitToReadAsync(token), "Unexpected events after execution completed.");
            return summary;
        }
    }

    private sealed class Script : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-owned-prompt-");

        public Script(string text)
        {
            Text = text;
            Path = System.IO.Path.Combine(_directory.FullName, "owned prompt.ps1");
            File.WriteAllText(Path, Text);
        }

        public string Path { get; }
        public string Text { get; }
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
