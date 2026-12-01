namespace PowerShellAnalyzer.Application.Models;

public enum DebuggerWatchEvaluationMode
{
    Automatic,
    Explicit
}

public sealed record DebuggerWatchResult(
    IReadOnlyList<object?> OutputObjects,
    IReadOnlyList<string> Errors,
    string DisplayValue = "",
    bool RequiresExplicitEvaluation = false)
{
    public bool WasCanceled { get; init; }
}
