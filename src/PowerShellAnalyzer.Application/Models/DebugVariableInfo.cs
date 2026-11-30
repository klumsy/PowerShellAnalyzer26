namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugVariableInfo(
    string Name,
    string TypeName,
    string DisplayValue,
    object? RawValue,
    bool IsTypeOnly = false);
