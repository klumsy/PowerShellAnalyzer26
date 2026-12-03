using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ReviewedExecutionStopIntegrationTests
{
    [Fact]
    public async Task AnOldExecutionIdCannotStopTheCurrentPipelineInTheSameRunspace()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("reviewed-stop-replaced");
        var oldId = Guid.NewGuid();
        var (first, firstPrompt) = await StartPromptAsync(session, oldId, timeout.Token);
        Assert.True(session.TryReplyToHostPrompt(firstPrompt.Id, new HostPromptResponse.Line("completed normally")));
        Assert.False((await FinishAsync(first, timeout.Token)).WasStopped);

        var currentId = Guid.NewGuid();
        var (current, prompt) = await StartPromptAsync(session, currentId, timeout.Token);
        Assert.False(await session.TryStopExecutionAsync(oldId, timeout.Token));
        Assert.False(await session.TryStopExecutionAsync(Guid.Empty, timeout.Token));
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("still running")));
        var summary = await FinishAsync(current, timeout.Token);
        Assert.False(summary.WasStopped);
        Assert.Equal("still running", Assert.Single(summary.OutputObjects));
    }

    [Fact]
    public async Task ExactStopCancelsTheReviewedPromptButNotAnUntrackedOrPeerPipeline()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("reviewed-stop-owner");
        await using var peer = new PowerShellSession("reviewed-stop-peer");
        var key = Guid.NewGuid();
        var (target, targetPrompt) = await StartPromptAsync(session, key, timeout.Token);
        var (untracked, peerPrompt) = await StartPromptAsync(peer, null, timeout.Token);
        Assert.False(await peer.TryStopExecutionAsync(key, timeout.Token));
        Assert.True(await session.TryStopExecutionAsync(key, timeout.Token));
        Assert.True((await FinishAsync(target, timeout.Token)).WasStopped);
        Assert.False(await session.TryStopExecutionAsync(key, timeout.Token));
        Assert.False(session.TryReplyToHostPrompt(targetPrompt.Id, new HostPromptResponse.Line("too late")));

        Assert.True(peer.TryReplyToHostPrompt(peerPrompt.Id, new HostPromptResponse.Line("peer answered")));
        Assert.Equal("peer answered", Assert.Single((await FinishAsync(untracked, timeout.Token)).OutputObjects));

        var (next, nextPrompt) = await StartPromptAsync(session, null, timeout.Token);
        Assert.False(await session.TryStopExecutionAsync(key, timeout.Token));
        Assert.True(session.TryReplyToHostPrompt(nextPrompt.Id, new HostPromptResponse.Line("untracked answered")));
        Assert.Equal("untracked answered", Assert.Single((await FinishAsync(next, timeout.Token)).OutputObjects));
    }

    private static CancellationTokenSource Deadline()
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        source.CancelAfter(TimeSpan.FromSeconds(12));
        return source;
    }

    private static async Task<(ChannelReader<SessionEvent> Reader, HostPromptRequest Prompt)> StartPromptAsync(
        PowerShellSession session, Guid? execution, CancellationToken token)
    {
        var reader = await session.ExecuteAsync(new("Read-Host 'Waiting for reviewed stop'", ExecutionKind.SingleLine)
            { ForegroundExecutionId = execution, AllowHostInteraction = true }, token);
        await foreach (var item in reader.ReadAllAsync(token))
            if (item is HostPromptRequestedEvent prompt) return (reader, prompt.Request);
        throw new InvalidOperationException("PowerShell did not publish the pending prompt.");
    }

    private static async Task<ExecutionSummary> FinishAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        ExecutionSummary? result = null;
        await foreach (var item in reader.ReadAllAsync(token))
            if (item is ExecutionCompletedEvent completed) result = completed.Summary;
        return Assert.IsType<ExecutionSummary>(result);
    }
}
