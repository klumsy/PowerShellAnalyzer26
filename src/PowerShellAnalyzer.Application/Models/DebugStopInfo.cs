namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugStopInfo(
    string ScriptPath,
    int Line,
    int Column,
    string FunctionName,
    string InvocationName,
    int ActiveFrameIndex,
    IReadOnlyList<BreakpointInfo> Breakpoints,
    IReadOnlyList<DebugCallStackFrameInfo> CallStack,
    IReadOnlyList<DebugVariableInfo> Locals)
{
    // Zero is reserved for sessions that do not issue native stop IDs.
    public long StopId { get; init; }
    public bool IsAttachedRunspace { get; init; }
    public int? AttachedProcessId { get; init; }
    public bool WasPauseRequested { get; init; }
    public bool WasRunToCursor { get; init; }
    public bool WasOwnedScriptBreakpoint { get; init; }
}
