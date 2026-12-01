namespace PowerShellAnalyzer.Application.Models;

public enum OwnedDebuggerConsoleEventKind { Started, Text, Clear, Completed, Canceled }

public sealed record OwnedDebuggerConsoleEvent(long StopId, Guid SubmissionId, OwnedDebuggerConsoleEventKind Kind,
    string Text, DateTimeOffset Timestamp) : SessionEvent(Timestamp)
{
    public const int CommandLimit = 4096;
}
