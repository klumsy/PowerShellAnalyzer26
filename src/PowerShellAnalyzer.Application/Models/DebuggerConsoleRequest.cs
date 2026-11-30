namespace PowerShellAnalyzer.Application.Models;

public sealed record DebuggerConsoleRequest(Guid SubmissionId, long StopId, int FrameIndex, string CommandText);
