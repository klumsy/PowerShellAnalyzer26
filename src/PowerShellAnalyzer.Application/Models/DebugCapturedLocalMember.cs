namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugCapturedLocalMember(
    string Name, string Value, string? TypeName, IReadOnlyList<DebugCapturedLocalMember> Children)
{
    public string ValueDetails => TypeName is null ? Value : $"{TypeName}\n{Value}";
    public string? WatchSuffix { get; init; }
    public CapturedOutputField? ComparableField { get; init; }
    public string? ComparisonName { get; init; }
    public CapturedOutputScalar? ComparisonValue { get; init; }
    public DebugCapturedLocalShape? ChildShape { get; init; }
    public bool IsChildShapeComplete { get; init; }
}

public sealed record DebugCapturedLocalStructure(string Summary, IReadOnlyList<DebugCapturedLocalMember> Members)
{
    public bool IsShapeComplete { get; init; } = true;
    public DebugCapturedLocalShape? Shape { get; init; }
}

public enum DebugCapturedLocalShape { Array, StringKeys, Properties }
