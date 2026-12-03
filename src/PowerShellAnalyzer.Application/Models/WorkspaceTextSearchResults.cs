using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceTextBuffer(string FullPath, string Text, bool IsDirty, string? SavedText = null);

public abstract record WorkspaceSearchFileIdentity;

public sealed record WorkspaceFolderTextSource(string Text, WorkspaceSearchFileIdentity Identity);

public sealed record WorkspaceRegexOptions(string? ReplacementPattern = null);

public sealed record WorkspaceTextSearchResults(IReadOnlyList<WorkspaceTextMatch> Matches,
    bool ResultLimitReached, bool ScanLimitReached, int SkippedItems)
{
    public string? Error { get; init; }
}

public sealed record WorkspaceTextMatch(string FullPath, string RelativePath, int Line, int Column,
    string SourceLine, string Before, string MatchedText, string After, bool FromOpenBuffer, bool FromDraft = false,
    WorkspaceTextBuffer? OpenBuffer = null, WorkspaceSearchFileIdentity? Identity = null)
{
    public string? SourceFingerprint { get; init; }
    public string? ExpandedReplacement { get; init; }
    public static string Fingerprint(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));

    public string Location => $"{RelativePath}:{Line}:{Column}";
    public string SourceBadge => FromDraft ? "OPEN DRAFT" : FromOpenBuffer ? "OPEN TAB" : "";
    public string MatchPreview => MatchedText.Length == 0 ? "\u2502" : MatchedText;
    public string AccessibleName => $"{Location}{(FromOpenBuffer ? $", {SourceBadge}" : "")}, {Before}{(MatchedText.Length == 0 ? " [position] " : MatchedText)}{After}";

    public int? LocateIn(string text)
    {
        // Never walk an arbitrarily large editor buffer from a UI navigation callback.
        if (text.Length > MaxSourceCharacters)
        {
            return null;
        }

        var offset = 0;
        var remaining = text.AsSpan();
        for (var number = 1; number < Line; number++)
        {
            var newline = remaining.IndexOfAny('\r', '\n');
            if (newline < 0)
            {
                return null;
            }

            var width = remaining[newline] == '\r' && newline + 1 < remaining.Length && remaining[newline + 1] == '\n' ? 2 : 1;
            offset += newline + width;
            remaining = remaining[(newline + width)..];
        }

        var end = remaining.IndexOfAny('\r', '\n');
        return (end < 0 ? remaining : remaining[..end]).SequenceEqual(SourceLine) ? offset + Column - 1 : null;
    }

    public const int MaxSourceCharacters = 512 * 1024;
}
