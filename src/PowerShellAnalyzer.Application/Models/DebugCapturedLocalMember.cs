namespace PowerShellAnalyzer.Application.Models;

public sealed record DebugCapturedLocalMember(
    string Name, string Value, string? TypeName, IReadOnlyList<DebugCapturedLocalMember> Children)
{
    public string ValueDetails => TypeName is null ? Value : $"{TypeName}\n{Value}";
}

public sealed record DebugCapturedLocalStructure(string Summary, IReadOnlyList<DebugCapturedLocalMember> Members);
