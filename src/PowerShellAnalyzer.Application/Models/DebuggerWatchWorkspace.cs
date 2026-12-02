namespace PowerShellAnalyzer.Application.Models;

public sealed record DebuggerWatchWorkspace(IReadOnlyList<SavedWatchContext> Contexts)
{
    public const int MaxContexts = 64;
    public const int MaxRunspaceWatches = 128;
    public const int MaxExpressionCharacters = 256 * 1024;
}

public sealed record SavedWatchContext(string Key, bool PrivateScript, IReadOnlyList<SavedWatchDefinition> Watches);

public sealed record SavedWatchDefinition(string Expression, bool Enabled, int? PinOrder);
