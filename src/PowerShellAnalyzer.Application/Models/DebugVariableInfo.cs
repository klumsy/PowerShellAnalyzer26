namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugVariableInfo(
    string Name,
    string TypeName,
    string DisplayValue,
    object? RawValue,
    bool IsTypeOnly = false)
{
    public bool IsSummary { get; init; }
    public DebugCapturedLocalStructure? CapturedStructure { get; init; }
    public DebugVariableChange? Change { get; init; }
    public bool CanSetValue { get; init; }
    public bool CanEditCollection { get; init; }
}

public sealed record DebugVariableChange(string? PreviousTypeName, string? PreviousDisplayValue)
{
    public bool IsNew => PreviousTypeName is null;
}

public sealed record DebuggerLocalEditResult(bool WasApplied, string? Error = null, DebugStopInfo? RefreshedStop = null);
