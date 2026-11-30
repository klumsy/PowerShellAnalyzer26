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
    public bool IsAttachedRunspace { get; init; }
    public bool WasPauseRequested { get; init; }
}
