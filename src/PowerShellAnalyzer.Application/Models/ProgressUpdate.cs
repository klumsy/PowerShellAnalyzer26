namespace PowerShellAnalyzer.Application.Models;

public sealed record ProgressUpdate(
    int ActivityId,
    string Activity,
    string StatusDescription,
    int PercentComplete,
    int SecondsRemaining,
    bool IsCompleted = false)
{
    public int ParentActivityId { get; init; } = -1;
    public string? CurrentOperation { get; init; }
}
