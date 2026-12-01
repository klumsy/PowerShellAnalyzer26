using System.Security.Cryptography;
using System.Text;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class WorkspaceBreakpointAnchor
{
    private static readonly string EmptyLineHash = Hash(string.Empty);
    private readonly string _sourceHash;
    private readonly string[] _lineHashes;

    public WorkspaceBreakpointAnchor(string text)
    {
        _sourceHash = Hash(text);
        _lineHashes = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n')
            .Select(line => string.IsNullOrWhiteSpace(line) ? EmptyLineHash : Hash(line.Trim())).ToArray();
    }

    public static SavedBreakpointAnchor? Capture(string text, int line) => new WorkspaceBreakpointAnchor(text).Capture(line);

    public static int? Resolve(string text, int savedLine, SavedBreakpointAnchor anchor) =>
        new WorkspaceBreakpointAnchor(text).Resolve(savedLine, anchor);

    public SavedBreakpointAnchor? Capture(int line)
    {
        var index = line - 1;
        if (LineHash(index) is not { } statement || statement == EmptyLineHash)
        {
            return null;
        }

        return new SavedBreakpointAnchor(statement, LineHash(index - 1), LineHash(index + 1), _sourceHash);
    }

    public int? Resolve(int savedLine, SavedBreakpointAnchor anchor)
    {
        if (Matches(anchor.StatementHash, EmptyLineHash))
        {
            return null;
        }

        if (string.Equals(_sourceHash, anchor.SourceHash, StringComparison.OrdinalIgnoreCase))
        {
            return Matches(LineHash(savedLine - 1), anchor.StatementHash) ? savedLine : null;
        }

        var matches = Enumerable.Range(0, _lineHashes.Length)
            .Where(index => Matches(_lineHashes[index], anchor.StatementHash)).ToArray();
        if (matches.Length == 1)
        {
            return matches[0] + 1;
        }

        // Do not pick an arbitrary occurrence of a repeated statement in changed source.
        var contextual = matches.Where(index => Matches(LineHash(index - 1), anchor.PreviousLineHash) &&
            Matches(LineHash(index + 1), anchor.NextLineHash)).Take(2).ToArray();
        return contextual.Length == 1 ? contextual[0] + 1 : null;
    }

    public bool MatchesExactSource(int savedLine, SavedBreakpointAnchor anchor) =>
        Matches(_sourceHash, anchor.SourceHash) && !Matches(anchor.StatementHash, EmptyLineHash) &&
        Matches(LineHash(savedLine - 1), anchor.StatementHash);

    private string? LineHash(int index) => index >= 0 && index < _lineHashes.Length ? _lineHashes[index] : null;

    private static bool Matches(string? actual, string? expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
