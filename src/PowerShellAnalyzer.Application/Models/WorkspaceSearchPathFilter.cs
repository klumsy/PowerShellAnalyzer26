using System.IO.Enumeration;

namespace PowerShellAnalyzer.Application.Models;

public sealed class WorkspaceSearchPathFilter
{
    public const int MaxLength = 256;
    private const int MaxPatterns = 8;
    private readonly Pattern[] _include;
    private readonly Pattern[] _exclude;

    private WorkspaceSearchPathFilter(Pattern[] include, Pattern[] exclude)
    {
        _include = include;
        _exclude = exclude;
    }

    public static bool TryParse(string text, out WorkspaceSearchPathFilter? filter, out string? error)
    {
        filter = null;
        error = null;
        if (text.Length > MaxLength || text.Any(char.IsControl))
        {
            error = $"Use at most {MaxLength} characters on one line for the file filter.";
            return false;
        }

        var include = new List<Pattern>();
        var exclude = new List<Pattern>();
        foreach (var entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (include.Count + exclude.Count == MaxPatterns)
            {
                error = $"Use at most {MaxPatterns} file patterns.";
                return false;
            }

            var excluded = entry[0] == '!';
            var path = (excluded ? entry[1..].TrimStart() : entry).Replace('\\', '/');
            var parts = path.Split('/');
            if (path.Contains(':') || parts.Any(part => part is "" or "." or ".." ||
                    part != "**" && part.Contains("**", StringComparison.Ordinal)))
            {
                error = "Use relative file patterns. Put ** in its own path segment, and prefix exclusions with !.";
                return false;
            }

            (excluded ? exclude : include).Add(new(parts));
        }

        if (include.Count != 0 || exclude.Count != 0)
            filter = new(include.ToArray(), exclude.ToArray());
        return true;
    }

    public bool IncludesFile(string relativePath)
    {
        string[]? parts = null;
        return (_include.Length == 0 || _include.Any(pattern => pattern.Matches(relativePath, ref parts))) &&
            !_exclude.Any(pattern => pattern.Matches(relativePath, ref parts));
    }

    public bool IncludesDirectory(string relativePath)
    {
        string[]? parts = null;
        // Only a terminal ** exclusion covers every file below a matching folder.
        return !_exclude.Any(pattern => pattern.IsSubtree && pattern.Matches(relativePath, ref parts));
    }

    private sealed record Pattern(string[] Parts)
    {
        internal bool IsSubtree => Parts[^1] == "**";

        internal bool Matches(string path, ref string[]? pathParts)
        {
            if (Parts.Length == 1)
                return MatchesName(Parts[0], path.AsSpan(path.LastIndexOf('/') + 1));

            var names = pathParts ??= path.Split('/');
            var pattern = 0;
            var name = 0;
            var recursive = -1;
            var consumed = 0;
            while (name < names.Length)
            {
                if (pattern < Parts.Length && Parts[pattern] == "**")
                {
                    recursive = pattern++;
                    consumed = name;
                }
                else if (pattern < Parts.Length && MatchesName(Parts[pattern], names[name]))
                {
                    pattern++;
                    name++;
                }
                else if (recursive >= 0)
                {
                    // Retry the latest recursive segment after consuming one more directory.
                    pattern = recursive + 1;
                    name = ++consumed;
                }
                else return false;
            }

            while (pattern < Parts.Length && Parts[pattern] == "**") pattern++;
            return pattern == Parts.Length;
        }

        private static bool MatchesName(string pattern, ReadOnlySpan<char> name) =>
            FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true);
    }
}
