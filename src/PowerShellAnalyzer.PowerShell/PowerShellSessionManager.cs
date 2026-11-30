using System.Collections.Concurrent;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.PowerShell;

public sealed class PowerShellSessionManager(IObjectInspectionService objectInspection) : IPowerShellSessionManager
{
    private readonly ConcurrentBag<IPowerShellSession> _sessions = [];

    public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var session = new PowerShellSession(name, objectInspection);
        _sessions.Add(session);
        return Task.FromResult<IPowerShellSession>(session);
    }

    public async ValueTask DisposeAsync()
    {
        while (_sessions.TryTake(out var session))
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }
}
