namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugStopInfo(
    string ScriptPath,
    int Line,
    int Column,
    string FunctionName,
    string InvocationName,
    IReadOnlyList<BreakpointInfo> Breakpoints,
    IReadOnlyList<string> CallStack,
    IReadOnlyList<DebugVariableInfo> Locals);
