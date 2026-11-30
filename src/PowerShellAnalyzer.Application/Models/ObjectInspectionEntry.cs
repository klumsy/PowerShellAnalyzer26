namespace PowerShellAnalyzer.Application.Models;

public sealed record ObjectInspectionEntry(
    string Name, string Value, object? RawValue = null, Type? ValueType = null, bool IsWritable = false, bool IsError = false)
{
    public string? Category { get; init; }
    internal bool IsDeferred { get; init; }
    internal Type? DeferredGetterType { get; init; }
    public bool CanReadLive => DeferredGetterType is not null;
    public bool CanEditCollection { get; init; }
}
