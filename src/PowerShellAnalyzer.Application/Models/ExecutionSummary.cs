namespace PowerShellAnalyzer.Application.Models;

public sealed record ExecutionSummary(
    string CommandText,
    bool WasStopped,
    IReadOnlyList<object?> OutputObjects,
    IReadOnlyList<string> Errors,
    DebugStopInfo? DebugStopInfo = null);
