namespace PowerShellAnalyzer.Application.Models;

public sealed record UserSnippet(Guid Id, SnippetDefinition Definition);

public sealed record UserSnippetSnapshot(Guid Revision, IReadOnlyList<UserSnippet> Entries)
{
    public static UserSnippetSnapshot Empty { get; } = new(Guid.Empty, []);
    public const int MaximumEntries = 128;
}

public static class UserSnippetValidation
{
    public static string? GetError(SnippetDefinition? snippet)
    {
        if (snippet?.Name is not { Length: > 0 and <= 64 } name || name != name.Trim() || name.Any(char.IsControl))
            return "Use a snippet name of 1 to 64 characters.";
        if (snippet.Description is not { Length: <= 240 } description || description.Any(char.IsControl))
            return "Use a single-line description of at most 240 characters.";
        var maxBody = snippet.UsesTabStops ? NumberedSnippetTemplate.MaximumTemplateLength : 16384;
        if (snippet.ScriptText is not { Length: > 0 } body || body.Length > maxBody || string.IsNullOrWhiteSpace(body) || body.Contains('\0'))
            return snippet.UsesTabStops ? "Enter a numbered template of 1 to 65,536 characters." :
                "Enter a PowerShell body of 1 to 16,384 characters.";
        if (snippet.Prefixes is { } prefixes && (prefixes.Count > 8 ||
            prefixes.Any(prefix => prefix is not { Length: > 0 and <= 64 } || prefix != prefix.Trim() || prefix.Any(char.IsControl))))
            return "Use at most eight nonempty search prefixes of up to 64 characters.";
        if (snippet.UsesTabStops)
        {
            if (snippet.EditableFields is { Count: > 0 }) return "Use either numbered tab stops or exact-text fields, not both.";
            return NumberedSnippetTemplate.TryParse(body, out _, out var error) ? null : error;
        }
        if (snippet.EditableFields is { Count: > 0 } fields &&
            (fields.Any(field => field is null || field.Any(char.IsControl)) || SnippetFieldLayout.Resolve(snippet).Count == 0))
            return "Enter up to 12 distinct field values that occur exactly in the body without touching or overlapping. Up to 64 occurrences are supported.";
        return null;
    }
}
