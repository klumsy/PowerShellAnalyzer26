using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public sealed record SavedBreakpointAnchor(
    string StatementHash,
    string? PreviousLineHash,
    string? NextLineHash,
    string SourceHash)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool VerifiedForPrivateLaunch { get; init; }
}
