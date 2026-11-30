namespace PowerShellAnalyzer.Application.Models;

public sealed record SnippetDefinition(
    string Name, string Description, string ScriptText, IReadOnlyList<string>? EditableFields = null);
