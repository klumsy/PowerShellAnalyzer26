using System.Text.Json;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class FileSnippetCatalog : ISnippetCatalog
{
    private readonly string _snippetDirectory;

    public FileSnippetCatalog(string snippetDirectory)
    {
        _snippetDirectory = snippetDirectory;
    }

    public async Task<IReadOnlyList<SnippetDefinition>> GetSnippetsAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_snippetDirectory))
        {
            return Array.Empty<SnippetDefinition>();
        }

        var snippets = new List<SnippetDefinition>();

        foreach (var file in Directory.EnumerateFiles(_snippetDirectory, "*.json", SearchOption.AllDirectories))
        {
            await using var stream = File.OpenRead(file);
            var snippet = await JsonSerializer.DeserializeAsync<SnippetDefinition>(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (snippet is not null)
            {
                snippets.Add(snippet);
            }
        }

        return snippets
            .OrderBy(static snippet => snippet.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
