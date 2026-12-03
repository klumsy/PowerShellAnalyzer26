using System.Text.Json;
using Microsoft.Extensions.Logging;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class FileSnippetCatalog : ISnippetCatalog
{
    private readonly string _snippetDirectory;
    private readonly ILogger<FileSnippetCatalog>? _logger;

    public FileSnippetCatalog(string snippetDirectory, ILogger<FileSnippetCatalog>? logger = null)
    {
        _snippetDirectory = snippetDirectory;
        _logger = logger;
    }

    public async Task<IReadOnlyList<SnippetDefinition>> GetSnippetsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(_snippetDirectory))
        {
            return Array.Empty<SnippetDefinition>();
        }

        var snippets = new List<SnippetDefinition>();

        try
        {
            foreach (var file in Directory.EnumerateFiles(_snippetDirectory, "*.json", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(file);
                // Cross-platform extraction can expose macOS metadata as ordinary ._*.json files.
                if (name.StartsWith("._", StringComparison.Ordinal)) continue;
                try
                {
                    await using var stream = File.OpenRead(file);
                    var snippet = await JsonSerializer.DeserializeAsync<SnippetDefinition>(stream,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (snippet is null || string.IsNullOrWhiteSpace(snippet.Name) || string.IsNullOrWhiteSpace(snippet.ScriptText) ||
                        snippet.Description is null)
                    {
                        _logger?.LogWarning("Skipped incomplete snippet file {SnippetFile}.", name);
                        continue;
                    }
                    snippets.Add(snippet);
                }
                catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
                {
                    _logger?.LogWarning(error, "Could not load snippet file {SnippetFile}; other snippets remain available.", name);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(error, "Could not enumerate the bundled snippet folder.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return snippets
            .OrderBy(static snippet => snippet.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
