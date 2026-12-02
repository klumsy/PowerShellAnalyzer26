using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public sealed record SnippetDefinition(
    string Name, string Description, string ScriptText, IReadOnlyList<string>? EditableFields = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UsesTabStops = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Prefixes = null);
