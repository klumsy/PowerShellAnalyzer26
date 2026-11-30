namespace PowerShellAnalyzer.Application.Abstractions;

public interface IEditorAliasPreferenceStore
{
    Task<bool> LoadAsync(string profileRoot, CancellationToken cancellationToken = default);

    Task SaveAsync(string profileRoot, bool autoExpandAliases, CancellationToken cancellationToken = default);
}
