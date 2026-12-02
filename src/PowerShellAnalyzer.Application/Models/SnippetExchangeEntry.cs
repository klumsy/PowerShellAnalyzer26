namespace PowerShellAnalyzer.Application.Models;

public sealed record SnippetExchangeEntry(string Name, SnippetDefinition? Definition, string? Issue,
    string Preview = "", int FieldCount = 0);
