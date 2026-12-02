namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugCapturedLocalMember(
    string Name, string Value, string? TypeName, IReadOnlyList<DebugCapturedLocalMember> Children)
{
    public string ValueDetails => TypeName is null ? Value : $"{TypeName}\n{Value}";
    public string? WatchSuffix { get; init; }
    public CapturedOutputField? ComparableField { get; init; }
}

public sealed record DebugCapturedLocalStructure(string Summary, IReadOnlyList<DebugCapturedLocalMember> Members)
{
    public bool IsShapeComplete { get; init; } = true;
}
