namespace PowerShellAnalyzer.Application.Models;

public enum SourceSymbolKind { Function, Filter, Class, Enum, Method, Region }

public sealed record SourceSymbol(string Name, SourceSymbolKind Kind, string? Container, int Offset, int Line, int Column)
{
    public string DisplayName => Container is null ? Name : $"{Container}.{Name}";
    public int ScopeStart { get; init; } = Offset;
    public int ScopeEnd { get; init; } = Offset;
}

public sealed record DocumentMapEntry(SourceSymbol Symbol, int Depth);

public sealed record DocumentMapSnapshot(IReadOnlyList<DocumentMapEntry> Entries, string? Notice);

public sealed record WorkspaceSymbolBuffer(string Title, string? Path, string Text, bool IsCurrent);

public sealed record WorkspaceSymbolEntry(SourceSymbol Symbol, string? Path, string DisplayPath, string Source, WorkspaceSymbolBuffer? Buffer)
{
    public string Location => $"{DisplayPath}:{Symbol.Line}";
    public string AccessibleLabel => $"{Symbol.DisplayName}, {Symbol.Kind}, {Location}";
}

public sealed record WorkspaceSymbolSnapshot(IReadOnlyList<WorkspaceSymbolEntry> Entries, int SkippedSources, bool LimitReached);
