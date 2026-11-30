namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugCallStackFrameInfo(
    int Index,
    string FunctionName,
    string ScriptPath,
    int Line,
    int Column,
    string DisplayText,
    IReadOnlyList<DebugVariableInfo> Locals)
{
    public DebugDataTipSnapshot? DataTips { get; init; }
    public bool HasVerifiedLocalScope { get; init; }
    public bool IsHostInfrastructure { get; init; }
}
