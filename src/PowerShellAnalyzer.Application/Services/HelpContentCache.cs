using System.Collections.Concurrent;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class HelpContentCache : IHelpContentCache
{
    private readonly ConcurrentDictionary<string, Lazy<Task<HelpContent>>> _entries = new(StringComparer.OrdinalIgnoreCase);

    public Task<HelpContent> GetOrAddAsync(
        string commandName,
        Func<CancellationToken, Task<HelpContent>> factory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandName);
        ArgumentNullException.ThrowIfNull(factory);
        cancellationToken.ThrowIfCancellationRequested();

        var key = commandName.Trim();
        var lazy = _entries.GetOrAdd(
            key,
            _ => new Lazy<Task<HelpContent>>(() => factory(cancellationToken), LazyThreadSafetyMode.ExecutionAndPublication));

        return GetCachedValueAsync(key, lazy);
    }

    private async Task<HelpContent> GetCachedValueAsync(string key, Lazy<Task<HelpContent>> lazy)
    {
        try
        {
            return await lazy.Value.ConfigureAwait(false);
        }
        catch
        {
            _entries.TryRemove(key, out _);
            throw;
        }
    }
}
