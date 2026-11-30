using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SensitiveSessionOutputTests
{
    private const string CreateSecret = """
        $testSecret = ConvertTo-SecureString 'synthetic-session-secret' -AsPlainText -Force
        $testSecret | Add-Member ScriptMethod ToString { ConvertFrom-SecureString -SecureString $this -AsPlainText } -Force
        """;

    [Fact]
    public async Task TypedInformationDataDoesNotInvokeSecretStringification()
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("sensitive-information");
        var reader = await session.ExecuteAsync(new ExecutionRequest(CreateSecret + "\nWrite-Information -MessageData $testSecret"), deadline.Token);
        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(deadline.Token)) events.Add(item);
        Assert.Equal("<secure value>", Assert.Single(events.OfType<InformationReceivedEvent>()).Text);
        Assert.Empty(Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary.Errors);
    }

    [Fact]
    public async Task DebuggerConsoleFormatsTypedSecretWithoutInvokingItsExtension()
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("sensitive-debugger-display");
        var fixture = TestPaths.GetFixturePath("debug-console.ps1");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(fixture, 7, cancellationToken: deadline.Token));
        var source = CreateSecret + $"\n& '{fixture.Replace("'", "''", StringComparison.Ordinal)}'";
        var reader = await session.ExecuteAsync(new ExecutionRequest(source, ExecutionKind.File, fixture, fixture), deadline.Token);
        var stopped = await NextAsync<DebuggerStoppedEvent>();
        var reply = await session.ExecuteDebuggerCommandAsync("$testSecret", stopped.StopInfo.ActiveFrameIndex, deadline.Token);
        Assert.Empty(reply.Errors);
        Assert.Single(reply.OutputObjects);
        var displayed = await NextAsync<OutputReceivedEvent>();
        Assert.Equal("<secure value>", displayed.Text);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, deadline.Token);
        Assert.Empty((await NextAsync<ExecutionCompletedEvent>()).Summary.Errors);

        async Task<T> NextAsync<T>() where T : SessionEvent
        {
            while (await reader.WaitToReadAsync(deadline.Token))
            {
                while (reader.TryRead(out var item))
                {
                    if (item is T match) return match;
                }
            }
            throw new InvalidOperationException($"The session did not publish {typeof(T).Name}.");
        }
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        return deadline;
    }
}
