using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IOwnedScriptDebugLauncher
{
    Task<IOwnedScriptDebugInvocation> LaunchAsync(string sourcePath, string expectedSource,
        IReadOnlyList<OwnedScriptBreakpoint> breakpoints, CancellationToken ownerCancellation);
}

public interface IOwnedScriptDebugInvocation : IAsyncDisposable
{
    ChannelReader<SessionEvent> Events { get; }

    Task<bool> TryResumeAsync(long stopId, DebugResumeActionKind action);

    Task<bool> TryPauseAsync() => Task.FromResult(false);

    Task<bool> TryStopRunningAsync() => Task.FromResult(false);

    Task<bool> TryDetachAsync(long? stopId);

    bool TryReplyToHostPrompt(Guid requestId, HostPromptResponse response) => false;

    Task<bool> TryCancelHostPromptAsync(Guid requestId) => Task.FromResult(false);
}
