namespace PowerShellAnalyzer.Application.Models;

public readonly record struct ScriptSelectionRange(int Start, int End)
{
    public int Length => End - Start;

    public bool Contains(ScriptSelectionRange other) => Start <= other.Start && End >= other.End;
}
