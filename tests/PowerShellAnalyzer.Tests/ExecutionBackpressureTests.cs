using System.Globalization;
using System.Management.Automation;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ExecutionBackpressureTests
{
    [Fact]
    public async Task SlowConsumerGetsTheEntireOrderedStreamAndCanReuseLiveObjects()
    {
        const int total = 16_384;
        const int reportEvery = 4096;
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        await using var session = new PowerShellSession("slow-result-reader");
        var reader = await session.ExecuteAsync(new ExecutionRequest($$"""
            for ($i = 0; $i -lt {{total}}; $i++) {
                if ($i % {{reportEvery}} -eq 0) {
                    Write-Host "checkpoint:$i"
                    Write-Warning "warning:$i"
                    Write-Progress -Activity 'Sending results' -Status "sequence:$i"
                }
                [pscustomobject]@{ Sequence = $i; Sensor = 'North' }
            }
            """), token);
        var buffered = await WaitForPressureAsync(reader, token);
        Assert.Equal(ExecutionEventStream.DataCapacity, buffered.PendingDataCount);
        Assert.False(reader.Completion.IsCompleted);

        var results = new List<PSObject>();
        var checkpoints = new List<int>();
        var warnings = new List<int>();
        var progress = new List<int>();
        ExecutionSummary? summary = null;
        await foreach (var update in reader.ReadAllAsync(token))
        {
            Assert.Null(summary);
            switch (update)
            {
                case OutputReceivedEvent output:
                    var row = Assert.IsType<PSObject>(output.Value);
                    Assert.Equal(results.Count, row.Properties["Sequence"].Value);
                    results.Add(row);
                    if (results.Count % 512 == 0)
                        await Task.Delay(4, token);
                    break;
                case ConsoleTextReceivedEvent { Text: var text } when text.StartsWith("checkpoint:", StringComparison.Ordinal):
                    Record(checkpoints, text);
                    break;
                case WarningReceivedEvent warning:
                    Record(warnings, warning.Text);
                    break;
                case ProgressUpdatedEvent { Progress.StatusDescription: var status } when status.StartsWith("sequence:", StringComparison.Ordinal):
                    Record(progress, status);
                    break;
                case ExecutionCompletedEvent finished:
                    summary = finished.Summary;
                    break;
            }
        }

        Assert.Equal(total, results.Count);
        var expected = Enumerable.Range(0, total / reportEvery).Select(index => index * reportEvery).ToArray();
        Assert.Equal(expected, checkpoints);
        Assert.Equal(expected, warnings);
        Assert.Equal(expected, progress);
        Assert.NotNull(summary);
        Assert.Empty(summary.Errors);
        Assert.False(summary.WasStopped);
        Assert.Equal(total, summary.OutputObjects.Count);
        Assert.Equal(0, buffered.PendingDataCount);
        for (var index = 0; index < results.Count; index++)
            Assert.Same(results[index], summary.OutputObjects[index]);

        var admission = Assert.IsAssignableFrom<ResultVariableContext>(session.CaptureResultVariableContext());
        Assert.Equal(ResultVariableAssignment.Stored, await session.TryStoreResultVariableAsync(admission,
            "savedSensorRow", results[^1], token));
        var next = await DrainAsync(await session.ExecuteAsync(new ExecutionRequest("$savedSensorRow"), token), token);
        Assert.Same(results[^1], Assert.Single(next.OfType<OutputReceivedEvent>()).Value);

        void Record(List<int> values, string marker)
        {
            var value = int.Parse(marker.AsSpan(marker.IndexOf(':') + 1), CultureInfo.InvariantCulture);
            Assert.Equal(results.Count, value);
            values.Add(value);
        }
    }

    [Theory]
    [InlineData("object")]
    [InlineData("host")]
    [InlineData("warning")]
    [InlineData("multiline")]
    public async Task StopReleasesAProducerWithoutDrainingAndLeavesTheRunspaceReusable(string mode)
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        await using var session = new PowerShellSession("stop-while-reader-stalled");
        var command = mode switch
        {
            "host" => "$Host.UI.WriteLine(\"host:$i\")",
            "warning" => "Write-Warning -Message \"warning:$i\"",
            _ => "$i"
        };
        var script = mode == "multiline" ? """
            $Host.UI.Write("host:")
            $Host.UI.WriteLine((@('0') + (1..1023 | ForEach-Object { "host:$_" })) -join "`n")
            """ : $$"""
            for ($i = 0; $i -lt 1000000; $i++) { {{command}} }
            """;
        var reader = await session.ExecuteAsync(new ExecutionRequest(script), token);
        var full = await WaitForPressureAsync(reader, token);
        await session.StopAsync(token).WaitAsync(token);

        var updates = await DrainAsync(reader, token);
        var completed = Assert.IsType<ExecutionCompletedEvent>(updates[^1]);
        Assert.True(completed.Summary.WasStopped);
        Assert.Empty(completed.Summary.Errors);
        Assert.Equal(0, full.PendingDataCount);
        if (mode == "object")
        {
            var output = updates.OfType<OutputReceivedEvent>().Select(item => Assert.IsType<int>(item.Value)).ToArray();
            Assert.NotEmpty(output);
            Assert.Equal(Enumerable.Range(0, output.Length), output);
            Assert.Equal(output, completed.Summary.OutputObjects.Cast<int>());
        }
        else if (mode is "host" or "multiline")
        {
            Assert.Equal(Enumerable.Range(0, ExecutionEventStream.DataCapacity).Select(index => $"host:{index}"),
                updates.OfType<ConsoleTextReceivedEvent>().Select(item => item.Text));
        }
        else
        {
            var warnings = updates.OfType<WarningReceivedEvent>().ToArray();
            Assert.NotEmpty(warnings);
            Assert.Equal(Enumerable.Range(0, warnings.Length).Select(index => $"warning:{index}"),
                warnings.Select(item => item.Text));
        }

        var next = await DrainAsync(await session.ExecuteAsync(new ExecutionRequest("'ready for next command'"), token), token);
        Assert.Equal("ready for next command", Assert.Single(next.OfType<OutputReceivedEvent>()).Value);
        Assert.False(Assert.IsType<ExecutionCompletedEvent>(next[^1]).Summary.WasStopped);
    }

    [Fact]
    public async Task DisposingRunspaceUnblocksOutputEvenWithoutAReader()
    {
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        await using var session = new PowerShellSession("dispose-while-reader-stalled");
        var reader = await session.ExecuteAsync(new ExecutionRequest("1..100000 | ForEach-Object { $_ }"), token);
        await WaitForPressureAsync(reader, token);
        await session.DisposeAsync().AsTask().WaitAsync(token);
        var events = await DrainAsync(reader, token);
        Assert.True(Assert.IsType<ExecutionCompletedEvent>(events[^1]).Summary.WasStopped);
    }

    [Fact]
    public async Task PromptAndDebuggerFollowTheBurstAndTheSameScriptCanContinue()
    {
        const int total = ExecutionEventStream.DataCapacity * 2;
        using var deadline = CreateDeadline();
        var token = deadline.Token;
        await using var session = new PowerShellSession("prompt-and-debugger-after-pressure");
        var reader = await session.ExecuteAsync(new ExecutionRequest($$"""
            $null = Set-PSBreakpoint -Command Get-Date
            1..{{total}} | ForEach-Object { $_ }
            $label = Read-Host 'Burst complete'
            $null = Get-Date
            "Answer: $label"
            """) { AllowHostInteraction = true }, token);
        await WaitForPressureAsync(reader, token);

        var captured = new List<object?>();
        Guid prompt = Guid.Empty;
        var promptClosed = false;
        var resumed = false;
        long stopId = 0;
        await foreach (var update in reader.ReadAllAsync(token))
        {
            switch (update)
            {
                case OutputReceivedEvent item:
                    captured.Add(item.Value);
                    break;
                case HostPromptRequestedEvent requested:
                    Assert.Equal(total, captured.Count);
                    prompt = requested.Request.Id;
                    Assert.True(session.TryReplyToHostPrompt(prompt, new HostPromptResponse.Line("ready")));
                    break;
                case HostPromptClosedEvent closed:
                    Assert.Equal(prompt, closed.RequestId);
                    promptClosed = true;
                    break;
                case DebuggerStoppedEvent stopped:
                    Assert.True(promptClosed);
                    stopId = stopped.StopInfo.StopId;
                    Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stopId, token));
                    break;
                case DebuggerResumedEvent:
                    resumed = true;
                    break;
                case ExecutionCompletedEvent completed:
                    Assert.False(completed.Summary.WasStopped);
                    Assert.Empty(completed.Summary.Errors);
                    Assert.Equal(captured, completed.Summary.OutputObjects);
                    break;
            }
        }
        Assert.True(stopId > 0);
        Assert.True(resumed);
        Assert.Equal(total + 1, captured.Count);
        Assert.Equal("Answer: ready", captured[^1]);
    }

    private static async Task<ExecutionEventStream.DeliveryReader> WaitForPressureAsync(ChannelReader<SessionEvent> reader,
        CancellationToken token)
    {
        var buffered = Assert.IsType<ExecutionEventStream.DeliveryReader>(reader);
        while (!buffered.IsProducerWaiting)
            await Task.Delay(10, token);
        return buffered;
    }

    private static async Task<List<SessionEvent>> DrainAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        var result = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(token))
            result.Add(item);
        return result;
    }

    private static CancellationTokenSource CreateDeadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        return deadline;
    }
}
