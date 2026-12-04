using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public enum ResultSnapshotKind
{
    Scalar,
    Null,
    Sequence,
    Dictionary,
    Record,
    Deferred,
    Opaque,
    Redacted,
    Cycle,
    Truncated
}

public sealed record ResultSnapshotNode(string Name, string TypeName, string Text, ResultSnapshotKind Kind,
    IReadOnlyList<ResultSnapshotNode> Children)
{
    public string? KeyTypeName { get; init; }

    // Coverage of direct children, independent of whether their values or descendants were captured.
    public bool? ChildrenComplete { get; init; }
}

public sealed record ResultSnapshot(DateTimeOffset CapturedAt, int OutputCount,
    IReadOnlyList<ResultSnapshotNode> Roots, bool HasOmissions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OutputIncomplete { get; init; }

    public const int MaxRoots = 512;
    public const int MaxNodes = 6_000;
    public const int MaxDepth = 14;
    public const int MaxTextLength = 4_096;
    public const int MaxTotalText = 600_000;
}
