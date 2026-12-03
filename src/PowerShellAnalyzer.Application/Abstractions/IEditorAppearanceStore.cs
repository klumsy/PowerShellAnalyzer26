using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IEditorAppearanceStore
{
    Task<EditorAppearance> LoadAsync(string profileRoot, CancellationToken cancellationToken = default);
    Task SaveAsync(string profileRoot, EditorAppearance appearance, CancellationToken cancellationToken = default);
}
