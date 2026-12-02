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
    public long? SizeBytes { get; init; }
    public DateTime? LastModifiedUtc { get; init; }
}
