namespace PowerShellAnalyzer.Application.Models;

public enum BreakpointBatchChange
{
    Enable,
    Disable,
    Remove
}

public sealed record BreakpointBatchResult(int Changed, int Unchanged, int Failed);
