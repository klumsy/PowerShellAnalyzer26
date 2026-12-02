namespace PowerShellAnalyzer.Application.Models;

public sealed record ProviderEntry(
    string Name,
    string DisplayPath,
    bool IsContainer,
    string ProviderName,
    string? Root,
    string? Description,
    object? RawValue = null)
{
    public string? LiteralProviderPath { get; init; }
    public string? LocationPath { get; init; }
    public string? ParentLocationPath { get; init; }
    public long? SizeBytes { get; init; }
    public DateTime? LastModifiedUtc { get; init; }
}

public sealed record ProviderPathResolution(ProviderEntry? Entry, string? Error)
{
    public static ProviderPathResolution Unavailable { get; } = new(null, "Browse a path when this runspace is idle.");
}
