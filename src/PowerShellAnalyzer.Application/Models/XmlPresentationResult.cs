namespace PowerShellAnalyzer.Application.Models;

public sealed record XmlPresentationResult(
    string Text,
    bool IsWellFormed,
    string? ErrorMessage)
{
    public IReadOnlyList<XmlElementSpan> Elements { get; init; } = [];
    public bool IsOutlineLimited { get; init; }
    internal bool IsFragment { get; init; }
}

public sealed record XmlElementSpan(string Name, string Path, string? Key, int Line, int Start, int End, bool CanFold);
