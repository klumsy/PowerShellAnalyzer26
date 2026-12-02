namespace PowerShellAnalyzer.Application.Models;

public abstract record SessionEvent(DateTimeOffset Timestamp);

public sealed record HostPromptRequestedEvent(HostPromptRequest Request, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record HostPromptClosedEvent(Guid RequestId, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record ExecutionStartedEvent(string CommandText, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record OutputReceivedEvent(string Text, object? Value, DateTimeOffset Timestamp) : SessionEvent(Timestamp)
{
    public bool WriteToTranscript { get; init; }
}

public sealed record ConsoleTextReceivedEvent(string Text, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record ConsoleClearedEvent(DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record ErrorReceivedEvent(string Text, DateTimeOffset Timestamp) : SessionEvent(Timestamp)
{
    public RuntimeErrorSnapshot? Snapshot { get; init; }
}

public sealed record WarningReceivedEvent(string Text, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record VerboseReceivedEvent(string Text, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record DebugReceivedEvent(string Text, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record InformationReceivedEvent(string Text, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record ProgressUpdatedEvent(ProgressUpdate Progress, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record BreakpointChangedEvent(BreakpointInfo? Breakpoint, bool IsRemoved, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record TracepointHitEvent(TracepointHit Hit, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record TracepointLimitReachedEvent(int Limit, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record DebuggerStoppedEvent(DebugStopInfo StopInfo, DateTimeOffset Timestamp) : SessionEvent(Timestamp);

public sealed record DebuggerResumedEvent(DebugResumeActionKind Action, DateTimeOffset Timestamp) : SessionEvent(Timestamp)
{
    public int? RunToCursorLine { get; init; }
}

public sealed record DebuggerCommandStartedEvent(DebuggerConsoleRequest Request, DateTimeOffset Timestamp) : SessionEvent(Timestamp)
{
    public bool CanInterrupt { get; init; }
}

public sealed record DebuggerCommandCompletedEvent(DateTimeOffset Timestamp) : SessionEvent(Timestamp)
{
    public Guid? SubmissionId { get; init; }
    public long StopId { get; init; }
    public ExecutionSummary? Summary { get; init; }
}

public sealed record ExecutionCompletedEvent(ExecutionSummary Summary, DateTimeOffset Timestamp) : SessionEvent(Timestamp);
