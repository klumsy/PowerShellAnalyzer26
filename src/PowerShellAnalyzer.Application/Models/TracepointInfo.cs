using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public sealed record TracepointInfo(string Message, IReadOnlyList<string> Variables)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseCapturePlaceholders { get; init; }

    public bool SameDefinition(TracepointInfo other) => Message == other.Message &&
        UseCapturePlaceholders == other.UseCapturePlaceholders && Variables.SequenceEqual(other.Variables, StringComparer.Ordinal);
}
