using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface ISavedCommandHistoryStore
{
    Task<SavedCommandHistory> LoadAsync(string profileRoot, CancellationToken token = default);
    Task SaveAsync(string profileRoot, SavedCommandHistory history, CancellationToken token = default);
}
