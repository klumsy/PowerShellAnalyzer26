namespace PowerShellAnalyzer.Application.Models;

public sealed record ProgressUpdate(
    long SourceId,
    string Activity,
    string StatusDescription,
    int PercentComplete,
    int SecondsRemaining);
