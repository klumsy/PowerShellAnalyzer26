namespace PowerShellAnalyzer.Application.Models;

public sealed record ProgressUpdate(
    int ActivityId,
    string Activity,
    string StatusDescription,
    int PercentComplete,
    int SecondsRemaining,
    bool IsCompleted = false);
