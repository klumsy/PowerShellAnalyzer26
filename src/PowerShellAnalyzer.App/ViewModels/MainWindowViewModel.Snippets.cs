using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IUserSnippetStore _userSnippetStore;
    private readonly ISnippetExchange _snippetExchange;
    private IReadOnlyList<SnippetDefinition> _builtInSnippets = [];
    private IReadOnlyList<SnippetDefinition> _snippets = [];

    public IReadOnlyList<SnippetDefinition> Snippets => _snippets;

    private async Task InitializeSnippetLibraryAsync()
    {
        var builtIns = await _snippetCatalog.GetSnippetsAsync().ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isDisposing) return;
            _builtInSnippets = builtIns;
            PublishSnippetLibrary(UserSnippetSnapshot.Empty);
        });
        try { await ReloadUserSnippetsAsync(default).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Built-ins remain available. The library window exposes the read failure and a retry.
        }
    }

    internal SnippetLibraryViewModel CreateSnippetLibrary(string? selection) => new(_builtInSnippets, selection,
        ReloadUserSnippetsAsync, SaveUserSnippetsAsync, _snippetExchange);

    private async Task<UserSnippetSnapshot> ReloadUserSnippetsAsync(CancellationToken token)
    {
        var snapshot = await _userSnippetStore.ReadAsync(_artifactRoot, token).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!_isDisposing && !token.IsCancellationRequested) PublishSnippetLibrary(snapshot);
        });
        return snapshot;
    }

    private async Task<UserSnippetSnapshot> SaveUserSnippetsAsync(Guid revision, IReadOnlyList<UserSnippet> entries, CancellationToken token)
    {
        var snapshot = await _userSnippetStore.WriteAsync(_artifactRoot, revision, entries, token).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // A committed write is visible in this workbench even if the child window just closed.
            if (!_isDisposing) PublishSnippetLibrary(snapshot);
        });
        return snapshot;
    }

    private void PublishSnippetLibrary(UserSnippetSnapshot snapshot) => SetProperty(ref _snippets,
        _builtInSnippets.Concat(snapshot.Entries.Select(item => item.Definition))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray(), nameof(Snippets));
}
