using System.Reflection;
using System.Threading.Channels;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class HostPromptDeliveryUiTests
{
    [AvaloniaFact]
    public async Task DelayedDeliveryFromPriorExecutionDoesNotReplaceOrCloseCurrentPrompt()
    {
        var previous = Channel.CreateUnbounded<SessionEvent>();
        var current = Channel.CreateUnbounded<SessionEvent>();
        var manager = new EventSessionManager(previous, current);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(manager));
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        var card = UiTestHost.FindRequiredDescendant<HostPromptCard>(shell.Window);
        var now = DateTimeOffset.UtcNow;
        var prompt = new HostPromptRequest(Guid.NewGuid(), HostPromptKind.Text, "Current input", string.Empty, [], null);

        runspace.CommandText = "first request";
        await vm.RunCommandCommand.ExecuteAsync(null);
        runspace.CommandText = "next request";
        await vm.RunCommandCommand.ExecuteAsync(null);
        current.Writer.TryWrite(new ExecutionStartedEvent("next request", now));
        current.Writer.TryWrite(new HostPromptRequestedEvent(prompt, now));
        await UiTestHost.WaitForAsync(() => card.IsVisible && ReferenceEquals(runspace.PendingHostPrompt, prompt));

        previous.Writer.TryWrite(new ExecutionStartedEvent("first request", now));
        previous.Writer.TryWrite(new HostPromptRequestedEvent(prompt with { Id = Guid.NewGuid(), Title = "Retired input" }, now));
        previous.Writer.TryWrite(new ConsoleTextReceivedEvent("Delayed prior output delivered.", now));
        previous.Writer.TryWrite(new ExecutionCompletedEvent(new("first request", false, [], []), now));
        previous.Writer.TryComplete();
        await UiTestHost.WaitForAsync(() => runspace.ConsoleTranscript.Contains("Delayed prior output delivered.", StringComparison.Ordinal));
        Assert.Same(prompt, runspace.PendingHostPrompt);
        Assert.True(card.IsVisible);
        Assert.True(runspace.IsBusy);
        Assert.Equal("Waiting for PowerShell input.", runspace.StatusText);

        current.Writer.TryWrite(new HostPromptClosedEvent(prompt.Id, now));
        current.Writer.TryWrite(new ExecutionCompletedEvent(new("next request", false, [], []), now));
        current.Writer.TryComplete();
        await UiTestHost.WaitForAsync(() => !card.IsVisible && !runspace.IsBusy);
        Assert.Null(runspace.PendingHostPrompt);
    }

    private sealed class EventSessionManager(params Channel<SessionEvent>[] channels) : IPowerShellSessionManager
    {
        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var proxy = DispatchProxy.Create<IPowerShellSession, EventSession>();
            ((EventSession)(object)proxy).Channels = new Queue<Channel<SessionEvent>>(channels);
            return Task.FromResult(proxy);
        }

        public ValueTask DisposeAsync()
        {
            foreach (var channel in channels) channel.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    public class EventSession : DispatchProxy
    {
        public Queue<Channel<SessionEvent>> Channels { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_Name" => "delayed prompt delivery",
            "get_ActiveLocalRunspaceId" => null,
            nameof(IPowerShellSession.GetBreakpointSnapshot) => Array.Empty<BreakpointInfo>(),
            nameof(IPowerShellSession.GetDrivesAsync) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]),
            nameof(IPowerShellSession.GetPromptTextAsync) => Task.FromResult("PS> "),
            nameof(IPowerShellSession.ExecuteAsync) => Task.FromResult(Channels.Dequeue().Reader),
            nameof(IPowerShellSession.CompleteAsync) => Task.FromResult<IReadOnlyList<CompletionItem>>([]),
            nameof(IPowerShellSession.StopAsync) => Task.CompletedTask,
            nameof(IPowerShellSession.DisposeAsync) => ValueTask.CompletedTask,
            _ => throw new NotSupportedException(targetMethod?.Name)
        };
    }
}
