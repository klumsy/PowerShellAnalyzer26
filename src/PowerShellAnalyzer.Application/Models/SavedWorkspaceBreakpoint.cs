using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public sealed record SavedWorkspaceBreakpoint(
    string RunspaceName,
    BreakpointKind Kind,
    string? SourcePath,
    int Line,
    int Column,
    bool Enabled,
    string? Target = null,
    VariableBreakpointAccess? Access = null,
    string? Condition = null,
    TracepointInfo? Tracepoint = null,
    SavedBreakpointAnchor? Anchor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BreakpointHitFilter? HitFilter = null);
