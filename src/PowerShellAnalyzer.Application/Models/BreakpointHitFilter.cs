using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public sealed record BreakpointHitFilter([property: JsonRequired] BreakpointHitMode Mode, int Count)
{
    [JsonIgnore]
    public bool IsValid => Count > 0 && Enum.IsDefined(Mode);
}

public enum BreakpointHitMode
{
    Exactly,
    AtLeast,
    Multiple
}
