using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IEditorAliasPreferenceStore _editorAliasPreferenceStore;
    private bool _autoExpandAliases;
    private bool _editorPreferencesLoaded;
    private long _editorPreferenceRevision;
    private Task _editorPreferenceWrite = Task.CompletedTask;

    public bool AutoExpandAliases
    {
        get => _autoExpandAliases;
        set
        {
            if (!_isDisposing && SetProperty(ref _autoExpandAliases, value))
            {
                var revision = Interlocked.Increment(ref _editorPreferenceRevision);
                var previous = _editorPreferenceWrite;
                _editorPreferenceWrite = Task.Run(() => WriteEditorPreferenceAsync(previous, value, revision));
            }
        }
    }

    public bool EditorPreferencesLoaded
    {
        get => _editorPreferencesLoaded;
        private set => SetProperty(ref _editorPreferencesLoaded, value);
    }

    private async Task LoadEditorPreferencesAsync()
    {
        var enabled = await Task.Run(() => _editorAliasPreferenceStore.LoadAsync(_artifactRoot)).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isDisposing)
            {
                return;
            }

            // Applying a saved value is not an edit and must not write the profile.
            if (_editorPreferenceRevision == 0)
            {
                SetProperty(ref _autoExpandAliases, enabled, nameof(AutoExpandAliases));
            }
            EditorPreferencesLoaded = true;
        });
    }

    private async Task WriteEditorPreferenceAsync(Task previous, bool enabled, long revision)
    {
        await previous.ConfigureAwait(false);
        if (revision != Interlocked.Read(ref _editorPreferenceRevision))
        {
            return;
        }

        try
        {
            await _editorAliasPreferenceStore.SaveAsync(_artifactRoot, enabled).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!_isDisposing && revision == _editorPreferenceRevision)
                {
                    StatusText = "Could not save the Auto-expand Aliases preference.";
                }
            });
        }
    }
}
