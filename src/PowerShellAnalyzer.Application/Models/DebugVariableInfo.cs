namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugVariableInfo(
    string Name,
    string TypeName,
    string DisplayValue,
    object? RawValue,
    bool IsTypeOnly = false)
{
    public DebugVariableChange? Change { get; init; }
}

public sealed record DebugVariableChange(string? PreviousTypeName, string? PreviousDisplayValue)
{
    public bool IsNew => PreviousTypeName is null;
}
