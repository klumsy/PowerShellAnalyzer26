namespace PowerShellAnalyzer.Application.Models;

public sealed record RunToCursorRequest(long StopId, string SourcePath, string SourceText, int Line, int Column = 1);

public sealed record RunToCursorPosition(int Line, int Column);

public enum RunToCursorResult
{
    StopChanged,
    SourceChanged,
    NotExecutable,
    BreakpointUnavailable,
    Started
}
