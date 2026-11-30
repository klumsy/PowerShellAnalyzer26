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
    public long? SizeBytes { get; init; }
    public DateTime? LastModifiedUtc { get; init; }
}
