namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceTextDraft(string FullPath, string Text);

public sealed record WorkspaceTextSearchResults(IReadOnlyList<WorkspaceTextMatch> Matches,
    bool ResultLimitReached, bool ScanLimitReached, int SkippedItems);

public sealed record WorkspaceTextMatch(string FullPath, string RelativePath, int Line, int Column,
    string SourceLine, string Before, string MatchedText, string After, bool FromDraft)
{
    public string Location => $"{RelativePath}:{Line}:{Column}";
    public string AccessibleName => $"{Location}{(FromDraft ? ", open draft" : "")}, {Before}{MatchedText}{After}";

    public bool StillMatches(string text)
    {
        var remaining = text.AsSpan();
        for (var number = 1; number < Line; number++)
        {
            var newline = remaining.IndexOfAny('\r', '\n');
            if (newline < 0)
            {
                return false;
            }

            var width = remaining[newline] == '\r' && newline + 1 < remaining.Length && remaining[newline + 1] == '\n' ? 2 : 1;
            remaining = remaining[(newline + width)..];
        }

        var end = remaining.IndexOfAny('\r', '\n');
        return (end < 0 ? remaining : remaining[..end]).SequenceEqual(SourceLine);
    }
}
