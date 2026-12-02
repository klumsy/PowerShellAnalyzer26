using System.Security.Cryptography;
using System.Text;

namespace PowerShellAnalyzer.Application.Models;

public sealed record PortableBreakpointEntry(BreakpointKind Kind, string? RelativePath, string? SourceHash, int Line, int Column,
    string? Target = null, VariableBreakpointAccess? Access = null, string? Condition = null, TracepointInfo? Tracepoint = null,
    BreakpointHitFilter? HitFilter = null)
{
    public const int MaximumEntries = 256;

    public static string Fingerprint(string source) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));

    public SavedWorkspaceBreakpoint ToWorkspaceDefinition(string slot, string? path) =>
        new(slot, Kind, path, Line, Column, false, Target, Access, Condition, Tracepoint, HitFilter: HitFilter);

    public static bool IsPortablePath(string path) => path.Length is > 0 and <= 4096 && path.Split('/').All(segment =>
        segment.Length > 0 && segment is not ("." or "..") && segment[^1] is not ('.' or ' ') &&
        !segment.Any(ch => char.IsControl(ch) || ch is '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'));
}

public sealed record BreakpointSetExportTarget(BreakpointInfo Expected, string? SavedText, string? SavedHash,
    bool IsExactStatement = false);
public sealed record BreakpointSetExport(IReadOnlyList<PortableBreakpointEntry> Entries, int Skipped);
public sealed record BreakpointSetReviewRow(PortableBreakpointEntry Entry, string? Reason);
public sealed record ImportedBreakpoint(BreakpointInfo Point, string? SavedText);
